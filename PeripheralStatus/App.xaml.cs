using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using PeripheralStatus.Core;
using PeripheralStatus.Providers;
using PeripheralStatus.UI;

namespace PeripheralStatus;

public partial class App : Application
{
    private static Mutex? _singleInstance;

    private AppConfig _config = new();
    private UserSettings _settings = new();
    private readonly List<IBatteryProvider> _providers = new();
    private MainWindow? _window;
    private TrayIcon? _tray;
    private DispatcherTimer? _timer;
    private bool _refreshing;
    private readonly Dictionary<string, NotifyState> _notify = new();
    private EventWaitHandle? _showSignal;

    private const string ShowSignalName = "BatteryWidget.ShowWidget";

    /// <summary>The app's name (it was called "Battery Widget" up to v1.0).</summary>
    public const string AppName = "Peripheral Status";

    public static string BaseDir => AppContext.BaseDirectory;

    /// <summary>"v1.0" from the project's Version (patch number shown only when it isn't 0).</summary>
    public static string VersionText
    {
        get
        {
            var v = typeof(App).Assembly.GetName().Version ?? new Version(1, 0);
            return v.Build > 0 ? $"v{v.Major}.{v.Minor}.{v.Build}" : $"v{v.Major}.{v.Minor}";
        }
    }
    private static string ConfigPath => Path.Combine(BaseDir, "devices.json");

    // Settings and logs live next to the exe when that folder is writable (easy to find),
    // otherwise (e.g. Program Files) in %APPDATA%\PeripheralStatus (or the old %APPDATA%\BatteryWidget if it exists).
    private static readonly Lazy<string> _dataDir = new(() =>
    {
        try
        {
            var probe = Path.Combine(BaseDir, ".write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return BaseDir;
        }
        catch
        {
            // Keep using the folder from the "Battery Widget" days if it exists, so nothing is lost.
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var old = Path.Combine(appData, "BatteryWidget");
            var dir = Directory.Exists(old) ? old : Path.Combine(appData, "PeripheralStatus");
            Directory.CreateDirectory(dir);
            return dir;
        }
    });
    public static string DataDir => _dataDir.Value;
    private static string SettingsPath => Path.Combine(DataDir, "settings.json");
    private static string HistoryPath => Path.Combine(DataDir, "history.csv");
    private static string ErrorLogPath => Path.Combine(DataDir, "error.log");

    private sealed class NotifyState
    {
        public bool LowWarned;
        public bool FullNotified;
        public bool WasCharging;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Never let one bad read take the widget down; note it in error.log instead.
        DispatcherUnhandledException += (_, ex) => { LogError(ex.Exception); ex.Handled = true; };
        TaskScheduler.UnobservedTaskException += (_, ex) => { LogError(ex.Exception); ex.SetObserved(); };

        // Mutex and event keep their "BatteryWidget" names on purpose: an old v1.0 copy and this
        // one then still count as the same app, so they never run side by side.
        _singleInstance = new Mutex(true, "BatteryWidget.SingleInstance", out bool isNew);
        if (!isNew && !e.Args.Contains("--dump"))
        {
            // Already running: ask that copy to show its widget, then quit.
            try { EventWaitHandle.OpenExisting(ShowSignalName).Set(); } catch { }
            Shutdown();
            return;
        }

        _config = LoadConfig();
        _settings = LoadSettings();
        foreach (var d in _config.Devices)
        {
            IBatteryProvider? p = d.Type.ToLowerInvariant() switch
            {
                "logitech-hidpp" => new LogitechHidppProvider(d),
                "bluetooth" => new BluetoothProvider(d),
                "gamepad" => new GamepadProvider(d),
                _ => null,
            };
            if (p != null) _providers.Add(p);
        }
        _discovery = new DeviceDiscovery(_config.Devices);
        if (e.Args.Contains("--demo")) _providers.Add(new DemoProvider());
        int statesAt = Array.IndexOf(e.Args, "--states");
        _previewOnly = statesAt >= 0;
        if (_previewOnly)
        {
            // Every state of every device as fake rows (no notices, no history), for checking the look.
            _providers.Clear();
            _providers.AddRange(StateProvider.All(statesAt + 1 < e.Args.Length ? e.Args[statesAt + 1] : null));
        }

        if (e.Args.Contains("--dump"))
        {
            // Diagnostics: read every device once, write the result next to the exe, and quit.
            _ = Task.Run(async () =>
            {
                var results = await ReadAllAsync();
                var lines = results.Select(r =>
                    $"{r.Name} | connected={r.Connected} | percent={r.Percent?.ToString() ?? "-"} | approx={r.ApproxLevel?.ToString() ?? "-"} | level={r.LevelText ?? "-"} | charging={r.Charging} | full={r.Full} | {r.Detail}");
                File.WriteAllLines(Path.Combine(DataDir, "dump.txt"), lines);
                Dispatcher.Invoke(Shutdown);
            });
            return;
        }

        _window = new MainWindow(_settings);
        _window.RefreshRequested += async () => await RefreshAsync();
        _window.HideRequested += HideWidget;
        _window.PositionChanged += SaveSettings;

        // Moves "Start with Windows" and the Start menu shortcut over from the old name.
        TrayIcon.MigrateFromOldName();
        _tray = new TrayIcon();
        _tray.ToggleRequested += ToggleWidget;
        _tray.RefreshRequested += async () => await RefreshAsync();
        _tray.TopmostChanged += on => { _settings.Topmost = on; _window.Topmost = on; SaveSettings(); };
        _tray.ResetPositionRequested += () => { _settings.Left = null; _settings.Top = null; _settings.Bottom = null; _window.SnapToCorner(); SaveSettings(); };
        _tray.ExitRequested += ExitApp;
        _tray.SetTopmostChecked(_settings.Topmost);
        _tray.IsDeviceHidden = IsHiddenDevice;
        _tray.DeviceHiddenChanged += SetDeviceHidden;
        _tray.IsWidgetVisible = () => _window.IsVisible;
        if (e.Args.Contains("--menu-preview"))
        {
            // Opens the tray menu once by itself, for checking its look in a screenshot.
            var preview = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            preview.Tick += (_, _) => { preview.Stop(); _tray.ShowMenuPreview(); };
            preview.Start();
        }

        if (!_settings.StartHidden && !e.Args.Contains("--hidden")) _window.Show();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(5, _config.RefreshSeconds)) };
        _timer.Tick += async (_, _) => await RefreshAsync();
        _timer.Start();

        // Refresh right away when a device is plugged in, unplugged, or (dis)connects over Bluetooth.
        _logEvents = e.Args.Contains("--log-events");
        _deviceWatcher = new DeviceChangeWatcher(_window);
        _deviceWatcher.Changed += () => OnDevicesChanged("device arrived / removed");
        // A paired Bluetooth device that (dis)connects often only flips its "connected" flag, with no
        // arrival message, so watch that flag too.
        _btWatcher = new BluetoothConnectionWatcher();
        _btWatcher.Changed += (name, on) => Dispatcher.BeginInvoke(() => OnDevicesChanged($"Bluetooth {(on ? "connected" : "disconnected")}: {name}"));

        // The Logitech receiver sends no Windows device event when only the headset is switched
        // on or off, so listen to its own HID++ notifications too.
        foreach (var l in _providers.OfType<LogitechHidppProvider>())
        {
            l.Changed += () => Dispatcher.BeginInvoke(() => OnDevicesChanged("Logitech receiver notice"));
            l.StartWatching();
        }

        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignalName);
        new Thread(() =>
        {
            while (_showSignal.WaitOne()) Dispatcher.BeginInvoke(ShowWidget);
        }) { IsBackground = true, Name = "show-signal" }.Start();

        _ = RefreshAsync();

        // Look for a newer release on GitHub a minute after start, then once a day.
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _updateTimer.Tick += async (_, _) =>
        {
            // Once a day; if GitHub couldn't be asked (offline, rate limit), again in an hour.
            bool ok = await CheckForUpdateAsync();
            _updateTimer.Interval = ok ? TimeSpan.FromHours(24) : TimeSpan.FromHours(1);
        };
        _updateTimer.Start();

        // `--fake-update v9.9`: shows the "Update available" row without asking GitHub (to check its look).
        int fakeAt = Array.IndexOf(e.Args, "--fake-update");
        if (fakeAt >= 0) _tray.SetUpdate(fakeAt + 1 < e.Args.Length ? e.Args[fakeAt + 1] : "v9.9", UpdateChecker.RepoUrl + "/releases", notify: false);
    }

    private DispatcherTimer? _updateTimer;

    private async Task<bool> CheckForUpdateAsync()
    {
        var current = typeof(App).Assembly.GetName().Version ?? new Version(1, 0);
        var (ok, newer) = await UpdateChecker.FindNewerAsync(current);
        if (newer != null) _tray?.SetUpdate(newer.Tag, newer.Url);
        return ok;
    }

    private DeviceChangeWatcher? _deviceWatcher;
    private BluetoothConnectionWatcher? _btWatcher;
    private bool _logEvents;

    /// <summary>`--log-events`: what triggered each refresh and what it found, in events.log (to measure delays).</summary>
    private void LogEvent(string text)
    {
        if (!_logEvents) return;
        try { File.AppendAllText(Path.Combine(DataDir, "events.log"), $"{DateTime.Now:HH:mm:ss.fff} {text}{Environment.NewLine}"); }
        catch { }
    }
    private DispatcherTimer? _settleTimer;
    private int _settleRound;
    private bool _pending;
    private bool _previewOnly;
    private DeviceDiscovery? _discovery;

    private bool IsHiddenDevice(string name) =>
        _settings.HiddenDevices.Contains(name, StringComparer.OrdinalIgnoreCase);

    private void SetDeviceHidden(string name, bool hidden)
    {
        _settings.HiddenDevices.RemoveAll(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (hidden) _settings.HiddenDevices.Add(name);
        SaveSettings();
        _ = RefreshAsync();
    }

    private readonly Dictionary<IBatteryProvider, ReadGuard<DeviceStatus>> _guards = new();
    private ReadGuard<IReadOnlyList<DeviceStatus>>? _discoveryGuard;
    private static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(10);

    /// <summary>Configured devices, then any other connected Bluetooth or USB device (found automatically).
    /// Every read has a time limit and never runs twice at once, so one stuck read can't stop the widget.</summary>
    private async Task<DeviceStatus[]> ReadAllAsync()
    {
        var configured = await Task.WhenAll(_providers.Select(p =>
        {
            if (!_guards.TryGetValue(p, out var g))
                _guards[p] = g = new ReadGuard<DeviceStatus>(p.Name, p.ReadAsync, ReadLimit);
            return g.ReadAsync(() => new DeviceStatus { Name = p.Name, Detail = "No answer" });
        }));
        if (_previewOnly || _discovery == null) return configured;

        var discovery = _discovery;
        _discoveryGuard ??= new ReadGuard<IReadOnlyList<DeviceStatus>>("Device discovery", discovery.ReadAsync, ReadLimit);
        var found = await _discoveryGuard.ReadAsync(() => Array.Empty<DeviceStatus>());
        return configured.Concat(found).ToArray();
    }

    // After a device event: read almost at once, then again after 2.5 s and 5 s more, because
    // Bluetooth and the Logitech receiver take a few seconds before they answer (a read takes < 1 s).
    private static readonly TimeSpan[] SettleSteps =
        { TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(2.5), TimeSpan.FromSeconds(5) };

    private void OnDevicesChanged(string why)
    {
        LogEvent("event: " + why);
        // Windows sends a burst of messages per device: a new one restarts the steps.
        _settleRound = 0;
        if (_settleTimer == null)
        {
            _settleTimer = new DispatcherTimer();
            _settleTimer.Tick += async (_, _) =>
            {
                _settleRound++;
                if (_settleRound >= SettleSteps.Length) _settleTimer!.Stop();
                else _settleTimer!.Interval = SettleSteps[_settleRound];
                await RefreshAsync();
            };
        }
        _settleTimer.Stop();
        _settleTimer.Interval = SettleSteps[0];
        _settleTimer.Start();
    }

    private async Task RefreshAsync()
    {
        if (_window == null) return;
        if (_refreshing)
        {
            _pending = true; // run again once the current read finishes
            return;
        }
        _refreshing = true;
        try
        {
            do
            {
                _pending = false;
                var results = await ReadAllAsync();
                // Devices the owner hid from the tray menu stay off the widget (and get no notices).
                var shown = results.Where(r => !IsHiddenDevice(r.Name)).ToArray();
                LogEvent("refresh: " + string.Join(", ", results.Where(r => r.Connected).Select(r => $"{r.Name} [{r.LevelText ?? r.Percent?.ToString() ?? r.Detail}]")));
                _window.Update(shown);
                _tray?.Update(results);
                if (!_previewOnly)
                {
                    Notify(shown);
                    AppendHistory(results);
                }
            } while (_pending);
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>One line per device per refresh, so readings can be checked over hours or days.</summary>
    private static void AppendHistory(IEnumerable<DeviceStatus> results)
    {
        try
        {
            if (DateTime.Now - _lastPrune > TimeSpan.FromHours(6)) PruneHistory();
            bool header = !File.Exists(HistoryPath);
            using var w = new StreamWriter(HistoryPath, append: true);
            if (header) w.WriteLine("time,device,connected,percent,level,charging,detail");
            var now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            // Devices that send no battery data (connection only) would just repeat the same line.
            foreach (var r in results.Where(r => !r.NoBattery))
                w.WriteLine($"{now},{Csv(r.Name)},{r.Connected},{r.Percent?.ToString() ?? ""},{Csv(r.LevelText ?? "")},{r.Charging},{Csv(r.Detail)}");
        }
        catch
        {
        }
    }

    private const int HistoryDays = 30;
    private const long ErrorLogMaxBytes = 1_000_000;
    private static DateTime _lastPrune = DateTime.MinValue;

    /// <summary>Keeps only the last 30 days of history.csv (checked at start, then every 6 hours).</summary>
    private static void PruneHistory()
    {
        _lastPrune = DateTime.Now;
        try
        {
            // The old size-based backup is no longer used.
            var old = Path.Combine(DataDir, "history.old.csv");
            if (File.Exists(old)) File.Delete(old);
            if (!File.Exists(HistoryPath)) return;

            var cutoff = DateTime.Now.AddDays(-HistoryDays).ToString("yyyy-MM-dd HH:mm:ss");
            var lines = File.ReadAllLines(HistoryPath);
            // Rows start with "yyyy-MM-dd HH:mm:ss", so text order is time order.
            var keep = lines.Skip(1).Where(l => l.Length >= 19 && string.CompareOrdinal(l, 0, cutoff, 0, 19) >= 0).ToList();
            if (keep.Count == lines.Length - 1) return;
            var tmp = HistoryPath + ".tmp";
            File.WriteAllLines(tmp, new[] { lines.Length > 0 ? lines[0] : "time,device,connected,percent,level,charging,detail" }.Concat(keep));
            File.Move(tmp, HistoryPath, overwrite: true);
        }
        catch
        {
        }
    }

    private static string Csv(string s) => s.Contains(",") || s.Contains("\"") ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    private static readonly object ErrorLogLock = new();

    internal static void LogError(Exception ex)
    {
        // Called from the UI thread and from the finalizer thread (unobserved task exceptions).
        lock (ErrorLogLock)
        try
        {
            // Size cap: past 1 MB, keep only the newest half.
            var info = new FileInfo(ErrorLogPath);
            if (info.Exists && info.Length > ErrorLogMaxBytes)
            {
                var text = File.ReadAllText(ErrorLogPath);
                var tail = text[^(int)Math.Min(text.Length, ErrorLogMaxBytes / 2)..];
                int cut = tail.IndexOf("\n\n", StringComparison.Ordinal); // start at a whole entry
                File.WriteAllText(ErrorLogPath, cut >= 0 ? tail[(cut + 2)..] : tail);
            }
            File.AppendAllText(ErrorLogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {ex}\n\n");
        }
        catch { }
    }

    /// <summary>Low battery and fully charged notices, once per event.</summary>
    private void Notify(IEnumerable<DeviceStatus> results)
    {
        foreach (var r in results)
        {
            if (!_notify.TryGetValue(r.Name, out var st)) _notify[r.Name] = st = new NotifyState();
            if (!r.Connected) continue;

            // Low battery: exact % or a coarse level (gamepads may report only Low / Empty and so on).
            int? level = r.Percent ?? r.ApproxLevel;
            if (!r.Charging && level is int l && l <= _config.LowBatteryPercent)
            {
                if (!st.LowWarned)
                {
                    var value = r.Percent is int p ? $"{p}%" : r.LevelText ?? $"~{l}%";
                    _tray?.ShowBalloon("Low battery", $"{r.Name}: {value}", warning: true);
                    st.LowWarned = true;
                }
            }
            else if (r.Charging || level is int l2 && l2 > _config.LowBatteryPercent + 5)
            {
                st.LowWarned = false;
            }

            // Fully charged: the device says so, or it reports 100% while charging, or it stopped
            // charging by itself with a near-full battery (how voltage-only headsets end a charge).
            bool full = r.Full
                || (r.Charging && r.PercentReliable && r.Percent == 100)
                || (st.WasCharging && !r.Charging && r.PercentReliable && r.Percent >= 95);
            if (full && !st.FullNotified)
            {
                _tray?.ShowBalloon("Fully charged", $"{r.Name} is at 100%. You can unplug it.", warning: false);
                st.FullNotified = true;
            }
            else if (!full && !r.Charging)
            {
                st.FullNotified = false;
            }

            st.WasCharging = r.Charging;
        }
    }

    private void ShowWidget()
    {
        if (_window == null) return;
        _window.Show();
        _window.Activate();
        _ = RefreshAsync();
        _settings.StartHidden = false;
        SaveSettings();
    }

    private void ToggleWidget()
    {
        if (_window == null) return;
        if (_window.IsVisible) HideWidget();
        else ShowWidget();
    }

    private void HideWidget()
    {
        _window?.Hide();
        _settings.StartHidden = true;
        SaveSettings();
    }

    private void ExitApp()
    {
        _timer?.Stop();
        _deviceWatcher?.Dispose();
        _btWatcher?.Dispose();
        _tray?.Dispose();
        _window?.Close();
        Shutdown();
    }

    private void SaveSettings()
    {
        try
        {
            // Write a temp file first, so a crash or power cut mid-write can't leave a broken settings.json.
            var tmp = SettingsPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_settings, JsonCtx.Default.UserSettings));
            File.Move(tmp, SettingsPath, overwrite: true);
        }
        catch
        {
        }
    }

    private static AppConfig LoadConfig()
    {
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(ConfigPath), JsonCtx.Default.AppConfig) ?? new AppConfig();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not read devices.json:\n" + ex.Message, AppName);
            return new AppConfig();
        }
    }

    private static UserSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
                return JsonSerializer.Deserialize(File.ReadAllText(SettingsPath), JsonCtx.Default.UserSettings) ?? new UserSettings();
        }
        catch
        {
        }
        return new UserSettings();
    }
}
