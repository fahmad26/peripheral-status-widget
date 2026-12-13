using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BatteryWidget.Core;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace BatteryWidget.Providers;

/// <summary>
/// Finds paired Bluetooth devices that are connected right now but are not in devices.json, so they
/// show up in the widget by themselves. Read-only: it never connects, disconnects or pairs anything.
/// A device that is already configured (matched by name, like its provider does) is skipped, and each
/// device appears once even if it has both a classic and an LE side (deduplicated by address and name).
/// </summary>
public sealed class BluetoothDiscovery
{
    private readonly string[] _knownNames;

    public BluetoothDiscovery(IEnumerable<DeviceConfig> configured)
    {
        _knownNames = configured
            .SelectMany(c => new[] { c.BluetoothName, c.Name })
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private bool IsKnown(string name) =>
        _knownNames.Any(k => name.Contains(k, StringComparison.OrdinalIgnoreCase));

    public async Task<IReadOnlyList<DeviceStatus>> ReadAsync()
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
        Regex.IsMatch(name, "bud|head|pods|ear|audio|speaker|sound", RegexOptions.IgnoreCase) ? "headset"
        : Regex.IsMatch(name, "keyboard|keys", RegexOptions.IgnoreCase) ? "keyboard"
        : Regex.IsMatch(name, "mouse|mx ", RegexOptions.IgnoreCase) ? "mouse"
        : Regex.IsMatch(name, "pad|controller|xbox|dualsense", RegexOptions.IgnoreCase) ? "gamepad"
        : "device";
}
