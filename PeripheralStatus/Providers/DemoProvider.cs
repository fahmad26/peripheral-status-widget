using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PeripheralStatus.Core;

namespace PeripheralStatus.Providers;

/// <summary>Fake charging device, shown only with --demo, to preview the charging bar and animation.</summary>
public sealed class DemoProvider : IBatteryProvider
{
    public string Name => "Demo (charging)";

    public Task<DeviceStatus> ReadAsync() => Task.FromResult(new DeviceStatus
    {
        Name = Name, Icon = "headset", Connected = true,
        ApproxLevel = 75, LevelText = "~75%", Charging = true, PercentReliable = false,
        ChargeStartLevel = 40, Detail = "Charging · was 40%",
    });
}

/// <summary>
/// `--states [g733|k6|fantech|other]`: one fake row per state each real provider can produce, to check the
/// rows look consistent. Keep these in step with the texts in the providers.
/// </summary>
public sealed class StateProvider : IBatteryProvider
{
    private readonly DeviceStatus _s;
    private StateProvider(DeviceStatus s) => _s = s;
    public string Name => _s.Name;
    public Task<DeviceStatus> ReadAsync() => Task.FromResult(_s);

    public static IEnumerable<IBatteryProvider> All(string? only)
    {
        var rows = new List<(string group, DeviceStatus s)>
        {
            ("g733", new() { Name = "G733 · full battery", Icon = "headset", Connected = true, Percent = 92, Detail = "Wireless" }),
            ("g733", new() { Name = "G733 · medium", Icon = "headset", Connected = true, Percent = 35, Detail = "Wireless" }),
            ("g733", new() { Name = "G733 · low", Icon = "headset", Connected = true, Percent = 12, Detail = "Wireless" }),
            ("g733", new() { Name = "G733 · charging", Icon = "headset", Connected = true, ApproxLevel = 70, LevelText = "~70%", Charging = true, PercentReliable = false, ChargeStartLevel = 40, Detail = "Charging · was 40%" }),
            ("g733", new() { Name = "G733 · fully charged", Icon = "headset", Connected = true, Percent = 100, Full = true, ChargeStartLevel = 40, Detail = "Fully charged · was 40%" }),
            ("g733", new() { Name = "G733 · headset off", Icon = "headset", Connected = false, Detail = "Off or out of range" }),
            ("g733", new() { Name = "G733 · no receiver", Icon = "headset", Connected = false, Detail = "Receiver not plugged in" }),

            ("k6", new() { Name = "K6 · Bluetooth", Icon = "keyboard", Connected = true, Percent = 99, PercentReliable = false, Detail = "Bluetooth" }),
            ("k6", new() { Name = "K6 · Bluetooth low", Icon = "keyboard", Connected = true, Percent = 18, PercentReliable = false, Detail = "Bluetooth" }),
            ("k6", new() { Name = "K6 · wired", Icon = "keyboard", Connected = true, ApproxLevel = 100, ChargeStartLevel = 60, Charging = true, PercentReliable = false, LevelText = "Wired", Detail = "Charging · was 60% on BT" }),
            ("k6", new() { Name = "K6 · wired, no BT % yet", Icon = "keyboard", Connected = true, ApproxLevel = 100, ChargeStartLevel = 0, Charging = true, PercentReliable = false, LevelText = "Wired", Detail = "Charging" }),
            ("k6", new() { Name = "K6 · off", Icon = "keyboard", Connected = false, Detail = "Not connected" }),

            ("fantech", new() { Name = "Fantech · dongle", Icon = "gamepad", Connected = true, NoBattery = true, Detail = "Dongle / cable" }),
            ("fantech", new() { Name = "Fantech · Bluetooth", Icon = "gamepad", Connected = true, NoBattery = true, Detail = "Bluetooth" }),
            ("fantech", new() { Name = "Fantech · off", Icon = "gamepad", Connected = false, Detail = "Not connected" }),

            // Devices found automatically (DeviceDiscovery)
            ("other", new() { Name = "Bluetooth earbuds", Icon = "headset", Connected = true, Percent = 64, Detail = "Bluetooth" }),
            ("other", new() { Name = "Bluetooth mouse", Icon = "mouse", Connected = true, NoBattery = true, Detail = "Bluetooth" }),
            ("other", new() { Name = "USB mouse", Icon = "mouse", Connected = true, NoBattery = true, Detail = "Dongle / cable" }),
            ("other", new() { Name = "USB microphone", Icon = "audio", Connected = true, NoBattery = true, Detail = "Dongle / cable" }),
        };
        return rows.Where(r => string.IsNullOrEmpty(only) || r.group == only).Select(r => (IBatteryProvider)new StateProvider(r.s));
    }
}
