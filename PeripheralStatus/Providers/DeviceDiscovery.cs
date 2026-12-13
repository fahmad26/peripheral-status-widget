using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using PeripheralStatus.Core;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace PeripheralStatus.Providers;

/// <summary>
/// Finds connected devices that are not in devices.json, so they show up in the widget by themselves:
///   - paired Bluetooth devices that are connected (battery % from Windows when it has one);
///   - external USB input devices: a wireless dongle or a cable (keyboards, mice, game controllers,
///     headsets). Internal laptop devices and virtual ones are left out.
/// Read-only: it never connects, disconnects or pairs anything, and sends nothing to a device.
/// A device that is already configured (by name, or by USB VID/PID) is skipped, and each device
/// appears once (classic + LE sides, several HID collections: deduplicated by address, container, name).
/// </summary>
public sealed class DeviceDiscovery
{
    private const string HidInterfaceClass = "{4D1E55B2-F16F-11CF-88CB-001111000030}";
    private const string InternalContainer = "{00000000-0000-0000-ffff-ffffffffffff}";

    private readonly string[] _knownNames;
    private readonly HashSet<string> _knownUsb = new(StringComparer.OrdinalIgnoreCase); // "VID_xxxx&PID_xxxx"
    private readonly bool _xinputTaken;

    public DeviceDiscovery(IEnumerable<DeviceConfig> configured)
    {
        var list = configured.ToList();
        _knownNames = list
            .SelectMany(c => new[] { c.BluetoothName, c.Name })
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        foreach (var c in list)
        {
            var m = Regex.Match(c.UsbMatch ?? "", @"VID_[0-9A-F]{4}&PID_[0-9A-F]{4}", RegexOptions.IgnoreCase);
            if (m.Success) _knownUsb.Add(m.Value);
            if (c.Type == "logitech-hidpp")
                foreach (var pid in c.ProductIds) _knownUsb.Add($"VID_{c.VendorId}&PID_{pid}");
        }
        // A gamepad entry without a USB id takes the first XInput controller, so leave those to it.
        _xinputTaken = list.Any(c => c.Type == "gamepad" && string.IsNullOrWhiteSpace(c.UsbMatch));
    }

    // Exact names only: the configured names, and the paired devices the configured providers matched.
    private bool IsKnown(string name) =>
        _knownNames.Any(k => name.Equals(k, StringComparison.OrdinalIgnoreCase))
        || BluetoothProvider.ClaimedNames.ContainsKey(name);

    public async Task<IReadOnlyList<DeviceStatus>> ReadAsync()
    {
        var bt = await ReadBluetoothAsync();
        var usb = await ReadUsbAsync();
        // A device seen both ways (or with a name already used) appears once.
        var names = new HashSet<string>(bt.Select(s => s.Name), StringComparer.OrdinalIgnoreCase);
        return bt.Concat(usb.Where(s => names.Add(s.Name))).ToList();
    }

    private async Task<List<DeviceStatus>> ReadBluetoothAsync()
    {
        var found = new List<(ulong addr, string name, string icon)>();
        try
        {
            foreach (var info in await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true)))
            {
                if (string.IsNullOrWhiteSpace(info.Name) || IsKnown(info.Name)) continue;
                using var dev = await BluetoothDevice.FromIdAsync(info.Id);
                if (dev?.ConnectionStatus != BluetoothConnectionStatus.Connected) continue;
                found.Add((dev.BluetoothAddress, info.Name, ClassicIcon(dev.ClassOfDevice.RawValue, info.Name)));
            }
            foreach (var info in await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true)))
            {
                if (string.IsNullOrWhiteSpace(info.Name) || IsKnown(info.Name)) continue;
                using var dev = await BluetoothLEDevice.FromIdAsync(info.Id);
                if (dev?.ConnectionStatus != BluetoothConnectionStatus.Connected) continue;
                found.Add((dev.BluetoothAddress, info.Name, LeIcon(dev.Appearance?.RawValue ?? 0, info.Name)));
            }
        }
        catch
        {
            // Bluetooth off or radio missing
        }

        var result = new List<DeviceStatus>();
        var seenAddr = new HashSet<ulong>();
        var seenName = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (addr, name, icon) in found)
        {
            if (!seenAddr.Add(addr) || !seenName.Add(name)) continue;
            int? pct = await BluetoothProvider.ReadBatteryPropertyAsync(addr.ToString("X12"));
            result.Add(pct is int p
                ? new DeviceStatus { Name = name, Icon = icon, Connected = true, Percent = p, Detail = "Bluetooth" }
                : new DeviceStatus { Name = name, Icon = icon, Connected = true, NoBattery = true, Detail = "Bluetooth" });
        }
        return result;
    }

    /// <summary>
    /// External USB input devices (dongles and cables), one row per physical device (device container).
    /// USB HID collections have instance ids "HID\VID_..."; Bluetooth ones start "HID\{0000...}", virtual
    /// ones use other enumerators, and the laptop's own devices share the computer's container.
    /// </summary>
    private async Task<List<DeviceStatus>> ReadUsbAsync()
    {
        const string InstKey = "System.Devices.DeviceInstanceId", ContKey = "System.Devices.ContainerId";
        const string PageKey = "System.DeviceInterface.Hid.UsagePage", UsageKey = "System.DeviceInterface.Hid.UsageId";
        var result = new List<DeviceStatus>();
        try
        {
            var aqs = $"System.Devices.InterfaceClassGuid:=\"{HidInterfaceClass}\" AND System.Devices.InterfaceEnabled:=System.StructuredQueryType.Boolean#True";
            var ifaces = await DeviceInformation.FindAllAsync(aqs, new[] { InstKey, ContKey, PageKey, UsageKey });

            var groups = new Dictionary<string, (string inst, HashSet<string> kinds)>(StringComparer.OrdinalIgnoreCase);
            foreach (var i in ifaces)
            {
                var inst = i.Properties.TryGetValue(InstKey, out var v) ? v as string ?? "" : "";
                var cont = i.Properties.TryGetValue(ContKey, out var c) ? c?.ToString() ?? "" : "";
                if (!inst.StartsWith(@"HID\VID_", StringComparison.OrdinalIgnoreCase)) continue;
                if (cont.Length == 0 || cont.Trim('{', '}').Equals(InternalContainer.Trim('{', '}'), StringComparison.OrdinalIgnoreCase)) continue;
                var vp = Regex.Match(inst, @"VID_[0-9A-F]{4}&PID_[0-9A-F]{4}", RegexOptions.IgnoreCase).Value;
                if (_knownUsb.Contains(vp)) continue;
                // XInput controllers ("IG_" collections) may be taken by a gamepad entry.
                if (_xinputTaken && inst.Contains("&IG_", StringComparison.OrdinalIgnoreCase)) continue;

                ushort page = i.Properties.TryGetValue(PageKey, out var pg) && pg is ushort p1 ? p1 : (ushort)0;
                ushort usage = i.Properties.TryGetValue(UsageKey, out var us) && us is ushort u1 ? u1 : (ushort)0;
                string? kind = (page, usage) switch
                {
                    (1, 6) => "keyboard",
                    (1, 2) => "mouse",
                    (1, 4) or (1, 5) => "gamepad",
                    (0x0C, 1) => "consumer",   // volume / mute buttons: audio devices
                    _ => null,
                };
                if (kind == null) continue;
                if (!groups.TryGetValue(cont, out var gr)) groups[cont] = gr = (inst, new HashSet<string>());
                gr.kinds.Add(kind);
            }

            foreach (var (cont, (inst, kinds)) in groups)
            {
                // Must sit on a real USB device (G HUB's virtual keyboard, for one, does not).
                if (!await HasUsbParentAsync(inst)) continue;
                string name = await ContainerNameAsync(cont) ?? "USB device";
                if (IsKnown(name)) continue;
                string icon = NameIcon(name);
                if (icon == "device")
                    icon = kinds.Contains("gamepad") ? "gamepad" : kinds.Contains("mouse") ? "mouse"
                         : kinds.Contains("keyboard") ? "keyboard" : "device";
                // Consumer-control-only devices are usually audio (USB microphones, speakers, DACs).
                if (icon == "device" && kinds.SetEquals(new[] { "consumer" })) icon = "audio";
                result.Add(new DeviceStatus
                {
                    Name = name, Icon = icon, Connected = true, NoBattery = true, Detail = "Dongle / cable",
                });
            }
        }
        catch
        {
            // enumeration failed: no USB rows this time
        }
        return result;
    }

    private static async Task<bool> HasUsbParentAsync(string instanceId)
    {
        const string ParentKey = "{4340a6c5-93fa-4706-972c-7b648008a5a7} 8"; // DEVPKEY_Device_Parent
        try
        {
            var dev = await DeviceInformation.CreateFromIdAsync(instanceId, new[] { ParentKey }, DeviceInformationKind.Device);
            return dev.Properties.TryGetValue(ParentKey, out var p) && p is string parent
                && parent.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static async Task<string?> ContainerNameAsync(string container)
    {
        try
        {
            var id = container.StartsWith("{") ? container : "{" + container + "}";
            var info = await DeviceInformation.CreateFromIdAsync(id, Array.Empty<string>(), DeviceInformationKind.DeviceContainer);
            return string.IsNullOrWhiteSpace(info?.Name) ? null : info.Name.Trim();
        }
        catch
        {
            return null;
        }
    }

    // Class of Device: major class in bits 8-12, minor in bits 2-7.
    private static string ClassicIcon(uint cod, string name)
    {
        uint major = (cod >> 8) & 0x1F, minor = (cod >> 2) & 0x3F;
        if (major == 4) return "headset";                       // audio / video
        if (major == 5)                                         // peripheral
        {
            if ((minor & 0x0F) is 1 or 2) return "gamepad";
            if ((minor & 0x10) != 0) return "keyboard";
            if ((minor & 0x20) != 0) return "mouse";
        }
        return NameIcon(name);
    }

    // GAP appearance: category in bits 6-15, subcategory in bits 0-5.
    private static string LeIcon(ushort appearance, string name)
    {
        int cat = appearance >> 6, sub = appearance & 0x3F;
        if (cat == 15) return sub switch { 1 => "keyboard", 2 => "mouse", 3 or 4 => "gamepad", _ => NameIcon(name) };
        if (cat == 37 || cat == 33) return "headset";            // hearing aid / audio sink
        return NameIcon(name);
    }

    private static string NameIcon(string name) =>
        Regex.IsMatch(name, "bud|head|pods|ear", RegexOptions.IgnoreCase) ? "headset"
        : Regex.IsMatch(name, "speaker|sound|audio|dac", RegexOptions.IgnoreCase) ? "audio"
        : Regex.IsMatch(name, @"\bmic|microphone", RegexOptions.IgnoreCase) ? "mic"
        : Regex.IsMatch(name, "keyboard|keys", RegexOptions.IgnoreCase) ? "keyboard"
        : Regex.IsMatch(name, "mouse|mx ", RegexOptions.IgnoreCase) ? "mouse"
        : Regex.IsMatch(name, "pad|controller|xbox|dualsense", RegexOptions.IgnoreCase) ? "gamepad"
        : "device";
}
