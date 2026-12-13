using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace PeripheralStatus.Core;

/// <summary>
/// Raises <see cref="Changed"/> when Windows reports a device arriving or leaving
/// (USB plug/unplug, Bluetooth HID connect/disconnect). Works while the widget is hidden.
/// </summary>
public sealed class DeviceChangeWatcher : IDisposable
{
    private const int WM_DEVICECHANGE = 0x0219;
    private const int DBT_DEVICEARRIVAL = 0x8000;
    private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
    private const int DBT_DEVNODES_CHANGED = 0x0007;
    private const int DBT_DEVTYP_DEVICEINTERFACE = 5;
    private const int DEVICE_NOTIFY_WINDOW_HANDLE = 0x0;
    private const int DEVICE_NOTIFY_ALL_INTERFACE_CLASSES = 0x4;

    private readonly HwndSource _source;
    private readonly IntPtr _notifyHandle;

    public event Action? Changed;

    public DeviceChangeWatcher(Window window)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        _source = HwndSource.FromHwnd(hwnd);
        _source.AddHook(WndProc);

        var filter = new DEV_BROADCAST_DEVICEINTERFACE
        {
            dbcc_size = Marshal.SizeOf<DEV_BROADCAST_DEVICEINTERFACE>(),
            dbcc_devicetype = DBT_DEVTYP_DEVICEINTERFACE,
        };
        _notifyHandle = RegisterDeviceNotification(hwnd, ref filter,
            DEVICE_NOTIFY_WINDOW_HANDLE | DEVICE_NOTIFY_ALL_INTERFACE_CLASSES);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_DEVICECHANGE)
        {
            int ev = wParam.ToInt32();
            // Only real arrivals/removals of device interfaces (USB, HID, Bluetooth HID).
            // DBT_DEVNODES_CHANGED is ignored: Windows sends it every few seconds for unrelated reasons.
            if (ev is DBT_DEVICEARRIVAL or DBT_DEVICEREMOVECOMPLETE)
                Changed?.Invoke();
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        _source.RemoveHook(WndProc);
        if (_notifyHandle != IntPtr.Zero) UnregisterDeviceNotification(_notifyHandle);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEV_BROADCAST_DEVICEINTERFACE
    {
        public int dbcc_size;
        public int dbcc_devicetype;
        public int dbcc_reserved;
        public Guid dbcc_classguid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 1)]
        public string dbcc_name;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr RegisterDeviceNotification(IntPtr recipient, ref DEV_BROADCAST_DEVICEINTERFACE filter, int flags);

    [DllImport("user32.dll")]
    private static extern bool UnregisterDeviceNotification(IntPtr handle);
}
