using System;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using PeripheralStatus.Core;
using HidSharp;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace PeripheralStatus.Providers;

/// <summary>
/// Bluetooth device (classic or LE) with an optional USB cable connection.
/// Battery % comes from, in order:
///   1. the value Windows stores on the device node (DEVPKEY_Bluetooth_Battery), when it has one;
///   2. the HID "Battery Strength" input report (Generic Device Controls 0x06, usage 0x20) that some
///      keyboards (such as the Keychron K6) send over Bluetooth HID but Windows does not show.
/// A present USB connection is shown as charging.
/// </summary>
public sealed class BluetoothProvider : IBatteryProvider
{
    private const string BatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
    private const string PresentKey = "System.Devices.Present";
    private const uint BatteryStrengthUsage = 0x00060020;

    private readonly DeviceConfig _cfg;
    private readonly int? _vid;
    private readonly int? _pid;

    public BluetoothProvider(DeviceConfig cfg)
    {
        _cfg = cfg;
        var m = Regex.Match(cfg.UsbMatch ?? "", @"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            _vid = int.Parse(m.Groups[1].Value, NumberStyles.HexNumber);
            _pid = int.Parse(m.Groups[2].Value, NumberStyles.HexNumber);
        }
    }

    public string Name => _cfg.Name;

    public async Task<DeviceStatus> ReadAsync()
    {
        bool usb = await IsUsbPresentAsync(_cfg.UsbMatch);
        var (btConnected, addr) = await FindBluetoothAsync();
        int? pct = null;
        bool reliable = true;
        if (btConnected)
        {
            pct = addr != null ? await ReadBatteryPropertyAsync(addr) : null;
            if (pct == null)
            {
                // The keyboard's own value: only measured when it (re)connects, so not "reliable"
                // (it never triggers "Fully charged").
                pct = await Task.Run(ReadHidBatteryStrength);
                reliable = false;
            }
        }

        // Keyboards like the K6 only step between a few levels, so show the level band, not a fake exact %.
        bool stepped = _cfg.Stepped && pct != null && !reliable;
        string? band = stepped ? (pct >= 70 ? "High" : pct >= 30 ? "Medium" : "Low") : null;
        string levelNote = stepped ? $" · level only ({BandRange(pct!.Value)})" : "";

        // Remember the last on-battery Bluetooth %, so cable mode can say where charging started.
        if (btConnected && !usb && pct != null) SaveLastPct(pct.Value);
        // The K6 sometimes fails a read; keep showing the last value it sent rather than flipping to "N/A".
        else if (btConnected && !usb && pct == null && LoadLastPct() is int kept) { pct = kept; reliable = false; }

        if (usb)
        {
            // On the cable (with or without Bluetooth too) the value can't be trusted while charging:
            // show "Wired", the bar green up to the last Bluetooth %, blue (animated) from there to 100%.
            int? last = LoadLastPct();
            return new DeviceStatus
            {
                Name = _cfg.Name, Icon = _cfg.Icon, Connected = true,
                Charging = true, PercentReliable = false,
                ApproxLevel = 100, ChargeStartLevel = last ?? 0, // unknown start: all blue
                LevelText = "Wired",
                Detail = last != null ? $"Charging · was {last}% on BT" : "Charging",
            };
        }

        if (btConnected)
        {
            return new DeviceStatus
            {
                Name = _cfg.Name, Icon = _cfg.Icon, Connected = true,
                Percent = stepped ? null : pct, ApproxLevel = stepped ? pct : null,
                PercentReliable = reliable,
                LevelText = band,
                NoBattery = pct == null, // no value at all: show the connection only, like other devices
                Detail = stepped ? "Bluetooth" + levelNote : "Bluetooth",
            };
        }

        return new DeviceStatus
        {
            Name = _cfg.Name, Icon = _cfg.Icon, Connected = false,
            Detail = addr == null ? "Not paired" : "Not connected",
        };
    }

    private string LastPctPath => System.IO.Path.Combine(App.DataDir,
        "last-" + string.Concat(_cfg.Name.Where(char.IsLetterOrDigit)).ToLowerInvariant() + ".txt");

    private void SaveLastPct(int pct)
    {
        try { System.IO.File.WriteAllText(LastPctPath, pct.ToString()); } catch { }
    }

    private int? LoadLastPct()
    {
        try { return int.TryParse(System.IO.File.ReadAllText(LastPctPath).Trim(), out var v) ? v : null; }
        catch { return null; }
    }

    // Same bands as Keychron's own battery indicator (green > 70%, blue 30-70%, red < 30%).
    private static string BandRange(int pct) => pct >= 70 ? "above 70%" : pct >= 30 ? "30–70%" : "below 30%";

    /// <summary>True when a USB device whose instance id contains <paramref name="usbMatch"/>
    /// (e.g. "VID_05AC&amp;PID_024F") is plugged in right now.</summary>
    internal static async Task<bool> IsUsbPresentAsync(string? usbMatch)
    {
        if (string.IsNullOrWhiteSpace(usbMatch)) return false;
        try
        {
            var aqs = $"System.Devices.DeviceInstanceId:~~\"{usbMatch}\"";
            var list = await DeviceInformation.FindAllAsync(aqs, new[] { PresentKey }, DeviceInformationKind.Device);
            return list.Any(d =>
                d.Id.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase) &&
                d.Properties.TryGetValue(PresentKey, out var p) && p is bool b && b);
        }
        catch
        {
            return false;
        }
    }

    private async Task<(bool connected, string? address)> FindBluetoothAsync()
    {
        var name = _cfg.BluetoothName ?? _cfg.Name;
        try
        {
            var classic = await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true));
            var info = Pick(classic, name);
            if (info != null)
            {
                using var dev = await BluetoothDevice.FromIdAsync(info.Id);
                if (dev != null)
                    return (dev.ConnectionStatus == BluetoothConnectionStatus.Connected, dev.BluetoothAddress.ToString("X12"));
            }

            var le = await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true));
            info = Pick(le, name);
            if (info != null)
            {
                using var dev = await BluetoothLEDevice.FromIdAsync(info.Id);
                if (dev != null)
                    return (dev.ConnectionStatus == BluetoothConnectionStatus.Connected, dev.BluetoothAddress.ToString("X12"));
            }
        }
        catch
        {
            // Bluetooth off or radio missing
        }
        return (false, null);
    }

    /// <summary>Names of paired devices that a configured device has claimed, so discovery skips
    /// exactly those (and not, say, a "Keychron K6 Pro" next to a configured "Keychron K6").</summary>
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> ClaimedNames =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The exact name first, then the first name that contains it.</summary>
    private static DeviceInformation? Pick(DeviceInformationCollection list, string name)
    {
        var info = list.FirstOrDefault(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                ?? list.FirstOrDefault(i => i.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        if (info != null) ClaimedNames[info.Name] = 0;
        return info;
    }

    internal static async Task<int?> ReadBatteryPropertyAsync(string address)
    {
        try
        {
            var aqs = $"System.Devices.DeviceInstanceId:~~\"{address}\"";
            var list = await DeviceInformation.FindAllAsync(aqs, new[] { BatteryKey }, DeviceInformationKind.Device);
            foreach (var d in list)
            {
                if (d.Properties.TryGetValue(BatteryKey, out var v) && v != null)
                {
                    var pct = Convert.ToInt32(v);
                    if (pct is >= 0 and <= 100) return pct;
                }
            }
        }
        catch
        {
        }
        return null;
    }

    /// <summary>Asks the Bluetooth HID collection that declares Battery Strength for its current value.</summary>
    private int? ReadHidBatteryStrength()
    {
        if (_vid == null || _pid == null) return null;
        try
        {
            var devices = DeviceList.Local.GetHidDevices(_vid.Value, _pid.Value)
                .Where(d => d.DevicePath.Contains("00001124", StringComparison.OrdinalIgnoreCase)   // classic BT HID
                         || d.DevicePath.Contains("00001812", StringComparison.OrdinalIgnoreCase)); // BLE HID
            foreach (var dev in devices)
            {
                HidSharp.Reports.ReportDescriptor rd;
                try { rd = dev.GetReportDescriptor(); } catch { continue; }

                foreach (var report in rd.InputReports)
                {
                    var item = report.DataItems.FirstOrDefault(di => di.Usages.GetAllValues().Contains(BatteryStrengthUsage));
                    if (item == null) continue;

                    // Some keyboards (the K6 does) answer GET_REPORT with whatever report they have
                    // cached, so keep asking until the reply carries the battery report id.
                    byte[]? hit = null;
                    for (int attempt = 0; attempt < 8 && hit == null; attempt++)
                    {
                        var buf = new byte[Math.Max(report.Length, 2)];
                        buf[0] = report.ReportID;
                        if (GetInputReport(dev.DevicePath, buf) && buf[0] == report.ReportID) hit = buf;
                    }
                    if (hit == null) continue;

                    int value = hit[1];
                    int max = item.LogicalMaximum > 0 ? item.LogicalMaximum : 100;
                    return Math.Clamp((int)Math.Round(100.0 * value / max), 0, 100);
                }
            }
        }
        catch
        {
        }
        return null;
    }

    private static bool GetInputReport(string path, byte[] buffer)
    {
        // Access 0 (no read/write) is enough for HidD_GetInputReport and works on keyboard
        // collections that Windows opens exclusively.
        var h = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h == new IntPtr(-1)) return false;
        try { return HidD_GetInputReport(h, buffer, buffer.Length); }
        finally { CloseHandle(h); }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sa, uint creation, uint flags, IntPtr template);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetInputReport(IntPtr handle, byte[] buffer, int length);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
