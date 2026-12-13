using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using PeripheralStatus.Core;
using Microsoft.Win32;

namespace PeripheralStatus.UI;

/// <summary>
/// System tray icon (the app icon) with a dark, rounded right-click menu:
/// actions, then gray info rows (each device's level and the last update time), toggles, Exit.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "PeripheralStatus";
    private const string OldRunName = "BatteryWidget";       // up to v1.0
    private const string ShortcutName = "Peripheral Status.lnk";
    private const string OldShortcutName = "Battery Widget.lnk";

    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _toggle;
    private readonly ToolStripMenuItem _topmost;
    private readonly ToolStripMenuItem _autostart;
    private readonly ToolStripSeparator _infoStart;
    private readonly List<ToolStripItem> _infoItems = new();
    /// <summary>"Devices >": the show / hide rows, in a side menu so a long list doesn't stretch the main one.</summary>
    private readonly ToolStripMenuItem _devices;
    private readonly ToolStripDropDownMenu _devicesMenu;

    private IReadOnlyCollection<DeviceStatus> _last = Array.Empty<DeviceStatus>();
    private DateTime? _updatedAt;

    public event Action? ToggleRequested;
    public event Action? RefreshRequested;
    public event Action<bool>? TopmostChanged;
    public event Action? ResetPositionRequested;
    public event Action? ExitRequested;

    /// <summary>Owner hid or showed a device (name, hidden) from the menu.</summary>
    public event Action<string, bool>? DeviceHiddenChanged;
    public Func<string, bool> IsDeviceHidden { get; set; } = _ => false;

    private bool _keepOpen;
    private readonly ToolStripMenuItem _update;
    private string? _updateUrl;

    /// <summary>Shows "Update available: vX.Y" in the menu (and a notice once per version).</summary>
    public void SetUpdate(string tag, string url, bool notify = true)
    {
        bool isNew = _update.Text != $"Update available: {tag}";
        _update.Text = $"Update available: {tag}";
        _update.Available = true;
        _updateUrl = url;
        if (isNew && notify) ShowBalloon("Update available", $"{App.AppName} {tag} is out. Right-click the tray icon to download it.", warning: false);
    }

    private static void OpenUrl(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { }
    }

    /// <summary>Lets the menu say "Show widget" or "Hide widget".</summary>
    public Func<bool>? IsWidgetVisible { get; set; }

    private static void Style(ToolStripDropDownMenu m)
    {
        m.ShowImageMargin = false;
        m.ShowCheckMargin = false;
        m.DropShadowEnabled = false; // the square GDI shadow looks wrong around rounded corners
        m.Renderer = new DarkMenuRenderer();
        m.Font = new Font("Segoe UI", 10f);
        m.BackColor = DarkMenuRenderer.Back;
        m.ForeColor = DarkMenuRenderer.Text;
        m.HandleCreated += (_, _) => StyleWindow(m.Handle);
    }

    public TrayIcon()
    {
        _menu = new ContextMenuStrip();
        Style(_menu);
        _devicesMenu = new ToolStripDropDownMenu();
        Style(_devicesMenu);
        _devices = new ToolStripMenuItem("Devices") { DropDown = _devicesMenu };

        _toggle = Action("Show widget", () => ToggleRequested?.Invoke());
        _menu.Items.Add(_toggle);
        _menu.Items.Add(Action("Refresh now", () => RefreshRequested?.Invoke()));
        _menu.Items.Add(Action("Reset widget position", () => ResetPositionRequested?.Invoke()));

        _infoStart = new ToolStripSeparator();
        _menu.Items.Add(_infoStart);
        _devices.Available = false;
        _menu.Items.Add(_devices);
        // Info rows go here (built each time the menu opens).
        _menu.Items.Add(new ToolStripSeparator());

        _topmost = Action("Always on top", () => { });
        _topmost.CheckOnClick = true;
        _topmost.CheckedChanged += (_, _) => TopmostChanged?.Invoke(_topmost.Checked);
        _menu.Items.Add(_topmost);

        _autostart = Action("Start with Windows", () => { });
        _autostart.CheckOnClick = true;
        _autostart.Checked = IsAutostart();
        _autostart.CheckedChanged += (_, _) => SetAutostart(_autostart.Checked);
        _menu.Items.Add(_autostart);

        _menu.Items.Add(new ToolStripSeparator());
        // Shown only when a newer release exists on GitHub; opens its download page.
        _update = Action("", () => { if (_updateUrl != null) OpenUrl(_updateUrl); });
        _update.Available = false;
        _menu.Items.Add(_update);
        _menu.Items.Add(new ToolStripMenuItem(App.AppName + " " + App.VersionText) { Enabled = false });
        _menu.Items.Add(Action("Exit", () => ExitRequested?.Invoke()));

        _menu.Opening += (_, _) => BuildDynamicPart();
        // Clicking a device row toggles it but keeps the menus open, so several can be changed at once.
        // ItemClicked comes before the menus start closing (a row's Click comes after), and the flag is
        // cleared once this click is handled, so any other item still closes the menu.
        _devicesMenu.ItemClicked += (_, e) =>
        {
            if (!e.ClickedItem!.Enabled) return; // the gray header
            _keepOpen = true;
            _devicesMenu.BeginInvoke(() => _keepOpen = false);
        };
        void StayOpen(object? _, ToolStripDropDownClosingEventArgs e)
        {
            if (_keepOpen && e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) e.Cancel = true;
        }
        _devicesMenu.Closing += StayOpen;
        _menu.Closing += StayOpen;

        _icon = new NotifyIcon
        {
            Text = App.AppName,
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ToggleRequested?.Invoke(); };
        SetAppIcon();
    }

    public void SetTopmostChecked(bool on) => _topmost.Checked = on;

    public void Update(IReadOnlyCollection<DeviceStatus> statuses)
    {
        _last = statuses;
        _updatedAt = DateTime.Now;

        // Status also lives in the tooltip; the icon itself stays the app icon.
        // Full names; a device with no battery data is listed by name only (the tooltip holds 127 characters).
        var parts = statuses.Where(s => s.Connected && !IsDeviceHidden(s.Name))
            .Select(s => s.NoBattery ? s.Name : $"{s.Name} {Value(s)}{(s.Charging ? "⚡" : "")}").ToList();
        var text = parts.Count == 0 ? App.AppName + " · no devices connected" : string.Join("\n", parts);
        _icon.Text = text.Length > 127 ? text[..126] + "…" : text;

        if (_menu.Visible) BuildDynamicPart();
    }

    public void ShowBalloon(string title, string text, bool warning)
        => _icon.ShowBalloonTip(5000, title, text, warning ? ToolTipIcon.Warning : ToolTipIcon.Info);

    /// <summary>Opens the menu above the bottom-right corner (for `--menu-preview` screenshots).</summary>
    public void ShowMenuPreview()
    {
        var wa = Screen.PrimaryScreen!.WorkingArea;
        _menu.AutoClose = false; // no tray click activated us, so it would close at once
        _menu.Show(new Point(wa.Right - 16, wa.Bottom - 8), ToolStripDropDownDirection.AboveLeft);
        var close = new System.Windows.Forms.Timer { Interval = 15000 };
        close.Tick += (_, _) => { close.Dispose(); _menu.Close(); _menu.AutoClose = true; _devicesMenu.AutoClose = true; };
        close.Start();
        if (_devices.Available)
        {
            _devicesMenu.AutoClose = false;
            _devices.ShowDropDown();
        }
    }

    // ---- menu content ----

    private void BuildDynamicPart()
    {
        _toggle.Text = IsWidgetVisible?.Invoke() == true ? "Hide widget" : "Show widget";

        _menu.SuspendLayout();
        foreach (var old in _infoItems) { _menu.Items.Remove(old); old.Dispose(); }
        _infoItems.Clear();

        int at = _menu.Items.IndexOf(_devices) + 1;
        void Info(string text)
        {
            var item = new ToolStripMenuItem(text) { Enabled = false };
            _menu.Items.Insert(at++, item);
            _infoItems.Add(item);
        }

        var connected = _last.Where(s => s.Connected).ToList();
        if (_updatedAt == null) Info("Reading devices…");
        else if (connected.Count == 0) Info("No devices connected");
        _devices.Available = connected.Count > 0;
        Info(UpdatedText());
        SizeItems(_menu);
        _menu.ResumeLayout();

        BuildDevicesMenu(connected);
    }

    /// <summary>One row per connected device: ✓ = shown on the widget; click to hide / show it.</summary>
    private void BuildDevicesMenu(List<DeviceStatus> connected)
    {
        _devicesMenu.SuspendLayout();
        foreach (var old in _devicesMenu.Items.Cast<ToolStripItem>().ToList()) { _devicesMenu.Items.Remove(old); old.Dispose(); }
        _devicesMenu.Items.Add(new ToolStripMenuItem("Click a device to show or hide it") { Enabled = false });
        foreach (var s in connected)
        {
            bool hidden = IsDeviceHidden(s.Name);
            var name = s.Name;
            var item = new ToolStripMenuItem(s.Name)
                { Checked = !hidden, Tag = hidden ? DarkMenuRenderer.MutedTag : null };
            item.Click += (_, _) =>
            {
                bool nowHidden = !IsDeviceHidden(name);
                DeviceHiddenChanged?.Invoke(name, nowHidden);
                item.Checked = !nowHidden;
                item.Tag = nowHidden ? DarkMenuRenderer.MutedTag : null;
                item.Invalidate();
            };
            _devicesMenu.Items.Add(item);
        }
        SizeItems(_devicesMenu);
        _devicesMenu.ResumeLayout();
    }

    private static string Value(DeviceStatus s)
        => s.NoBattery && s.Connected ? s.Detail
        : s.Percent is int p ? $"{p}%" : s.LevelText ?? (s.Connected ? "N/A" : "Not connected");

    private string UpdatedText()
    {
        if (_updatedAt is not DateTime t) return "Not updated yet";
        var mins = (int)(DateTime.Now - t).TotalMinutes;
        return mins < 1 ? "Updated just now" : mins == 1 ? "Updated 1 min ago" : $"Updated {mins} min ago";
    }

    /// <summary>Fixed row height and one width for all rows, so the layout is predictable.</summary>
    private static void SizeItems(ToolStripDropDownMenu menu)
    {
        int S(int px) => (int)Math.Round(px * menu.DeviceDpi / 96.0);

        menu.Padding = new Padding(S(5), S(6), S(5), S(6));
        int textW = menu.Items.OfType<ToolStripMenuItem>().Where(i => i.Available)
            .Max(i => TextRenderer.MeasureText(i.Text, menu.Font, Size.Empty, TextFormatFlags.NoPrefix).Width);
        int width = Math.Max(S(250), textW + DarkMenuRenderer.TextLeft(menu) + S(56));

        int height = 0;
        foreach (ToolStripItem item in menu.Items)
        {
            item.AutoSize = false;
            item.Margin = Padding.Empty;
            item.Size = new Size(width, item is ToolStripSeparator ? S(11) : S(29));
            if (item.Available) height += item.Height; // the update row is there only when needed
        }

        // The drop-down's own auto size ignores the item sizes above, so size it by hand.
        menu.AutoSize = false;
        menu.Size = new Size(width + menu.Padding.Horizontal, height + menu.Padding.Vertical);
    }

    private static ToolStripMenuItem Action(string text, Action onClick)
    {
        var item = new ToolStripMenuItem(text);
        item.Click += (_, _) => onClick();
        return item;
    }

    // ---- window look (Windows 11: rounded corners, dark border) ----

    private static bool IsWindows11 => Environment.OSVersion.Version.Build >= 22000;

    private static void StyleWindow(IntPtr hwnd)
    {
        if (!IsWindows11) return;
        int round = 2;          // DWMWCP_ROUND
        DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));   // DWMWA_WINDOW_CORNER_PREFERENCE
        int dark = 1;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));    // DWMWA_USE_IMMERSIVE_DARK_MODE
        int border = 0x00474747; // COLORREF (BGR)
        DwmSetWindowAttribute(hwnd, 34, ref border, sizeof(int));  // DWMWA_BORDER_COLOR
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Paints the menu like the Claude tray menu: dark, roomy rows, gray info text, no check boxes.</summary>
    private sealed class DarkMenuRenderer : ToolStripRenderer
    {
        public static readonly Color Back = Color.FromArgb(0x2B, 0x2B, 0x2B);
        public static readonly Color Text = Color.FromArgb(0xF3, 0xF3, 0xF3);
        private static readonly Color Muted = Color.FromArgb(0x9E, 0x9E, 0x9E);
        /// <summary>Tag for an enabled item drawn in the muted color (a hidden device).</summary>
        public const string MutedTag = "muted";
        private static readonly Color Hover = Color.FromArgb(0x3D, 0x3D, 0x3D);
        private static readonly Color Line = Color.FromArgb(0x48, 0x48, 0x48);

        private static int S(ToolStrip ts, int px) => (int)Math.Round(px * ts.DeviceDpi / 96.0);
        public static int TextLeft(ToolStrip ts) => S(ts, 18);

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
            => e.Graphics.Clear(Back);

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            if (IsWindows11) return; // DWM draws a rounded border
            using var pen = new Pen(Line);
            var r = e.AffectedBounds;
            e.Graphics.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            var ts = e.ToolStrip!;
            if (e.Item.Selected && e.Item.Enabled) FillHover(e.Graphics, ts, e.Item);
            if (e.Item is ToolStripMenuItem { Checked: true }) DrawCheck(e.Graphics, ts, e.Item);
            if (e.Item is ToolStripMenuItem { HasDropDown: true }) DrawChevron(e.Graphics, ts, e.Item);
        }

        private static void DrawChevron(Graphics g, ToolStrip ts, ToolStripItem item)
        {
            // ">" on the right: this row opens a side menu.
            float h = S(ts, 9), w = h / 2f;
            float x = item.Width - S(ts, 22) - w, y = (item.Height - h) / 2f;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(Muted, Math.Max(1.5f, S(ts, 15) / 10f))
                { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(pen, new[] { new PointF(x, y), new PointF(x + w, y + h / 2f), new PointF(x, y + h) });
        }

        private static void FillHover(Graphics g, ToolStrip ts, ToolStripItem item)
        {
            var r = new Rectangle(S(ts, 1), S(ts, 1), item.Width - S(ts, 2), item.Height - S(ts, 2));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = RoundRect(r, S(ts, 5));
            using var brush = new SolidBrush(Hover);
            g.FillPath(brush, path);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            var ts = e.ToolStrip!;
            int y = e.Item.Height / 2;
            using var pen = new Pen(Line);
            e.Graphics.DrawLine(pen, S(ts, 4), y, e.Item.Width - S(ts, 4), y);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            var ts = e.ToolStrip!;
            var item = e.Item;
            int left = TextLeft(ts) - ts.Padding.Left;
            var rect = new Rectangle(left, 0, item.Width - left - S(ts, 40), item.Height);
            TextRenderer.DrawText(e.Graphics, item.Text, item.Font, rect, item.Enabled && !MutedTag.Equals(item.Tag) ? Text : Muted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }

        private static void DrawCheck(Graphics g, ToolStrip ts, ToolStripItem item)
        {
            // A drawn check mark on the right (no check box), like a Windows 11 menu.
            float size = S(ts, 11);
            float x = item.Width - S(ts, 20) - size, y = (item.Height - size) / 2f;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(Text, Math.Max(1.5f, S(ts, 15) / 10f))
                { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(pen, new[]
            {
                new PointF(x, y + size * 0.55f),
                new PointF(x + size * 0.36f, y + size * 0.9f),
                new PointF(x + size, y + size * 0.12f),
            });
        }

        // No check boxes, images or arrows.
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { }
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { }

        private static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            int d = radius * 2;
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    // ---- icon and auto-start ----

    /// <summary>The app icon (same as the exe and Start menu), at the tray's size.</summary>
    private void SetAppIcon()
    {
        using var stream = typeof(TrayIcon).Assembly.GetManifestResourceStream("PeripheralStatus.app.ico");
        _icon.Icon = stream != null
            ? new Icon(stream, SystemInformation.SmallIconSize)
            : Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
    }

    /// <summary>
    /// The app was called "Battery Widget" (BatteryWidget.exe) up to v1.0. Moves its "Start with Windows"
    /// entry and Start menu shortcut to the new name and this exe, so both keep working.
    /// </summary>
    public static void MigrateFromOldName()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (key.GetValue(OldRunName) != null)
            {
                key.DeleteValue(OldRunName, false);
                key.SetValue(RunName, $"\"{Environment.ProcessPath}\"");
            }
        }
        catch { }

        try
        {
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            var oldLnk = System.IO.Path.Combine(programs, OldShortcutName);
            if (!System.IO.File.Exists(oldLnk) || Environment.ProcessPath is not string exe) return;
            var newLnk = System.IO.Path.Combine(programs, ShortcutName);
            if (!System.IO.File.Exists(newLnk))
            {
                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return;
                dynamic shell = Activator.CreateInstance(shellType)!;
                dynamic s = shell.CreateShortcut(newLnk);
                s.TargetPath = exe;
                s.WorkingDirectory = System.IO.Path.GetDirectoryName(exe);
                s.Description = "Battery and connection of your devices";
                s.Save();
            }
            if (System.IO.File.Exists(newLnk)) System.IO.File.Delete(oldLnk);
        }
        catch { }
    }

    private static bool IsAutostart()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunName) != null;
    }

    private static void SetAutostart(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) key.SetValue(RunName, $"\"{Environment.ProcessPath}\"");
        else key.DeleteValue(RunName, false);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
    }
}
