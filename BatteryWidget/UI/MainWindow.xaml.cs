using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using BatteryWidget.Core;

namespace BatteryWidget.UI;

public partial class MainWindow : Window
{
    private readonly UserSettings _settings;

    public event Action? RefreshRequested;
    public event Action? HideRequested;
    public event Action? PositionChanged;

    public MainWindow(UserSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        Topmost = settings.Topmost;

        SizeChanged += (_, _) => PlaceWindow();
        Loaded += (_, _) => PlaceWindow();
        SystemParameters.StaticPropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SystemParameters.WorkArea)) PlaceWindow();
        };
    }

    public void Update(IEnumerable<DeviceStatus> statuses)
    {
        Rows.ItemsSource = statuses.Select(s => new DeviceRow(s)).ToList();
        Updated.Text = "Updated " + DateTime.Now.ToString("HH:mm:ss");
    }

    public void SnapToCorner() => PlaceWindow();

    private void PlaceWindow()
    {
        var area = SystemParameters.WorkArea;
        if (_settings.Left is double l && _settings.Top is double t)
        {
            // Keep a dragged position, but never let it fall off screen.
            Left = Math.Clamp(l, area.Left, Math.Max(area.Left, area.Right - ActualWidth));
            Top = Math.Clamp(t, area.Top, Math.Max(area.Top, area.Bottom - ActualHeight));
            return;
        }
        Left = area.Right - ActualWidth - 4;
        Top = area.Bottom - ActualHeight - 4;
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        DragMove();
        _settings.Left = Left;
        _settings.Top = Top;
        PositionChanged?.Invoke();
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke();

    private void OnHide(object sender, RoutedEventArgs e) => HideRequested?.Invoke();

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // Tool window: keeps the widget out of Alt+Tab.
        var hwnd = new WindowInteropHelper(this).Handle;
        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW);
    }

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
