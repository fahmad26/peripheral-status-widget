using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using PeripheralStatus.Core;
using Windows.Gaming.Input;
using Windows.System.Power;

namespace PeripheralStatus.Providers;

/// <summary>
/// Gamepad battery. First tries Windows.Gaming.Input (real % and charging, when the driver reports it),
/// then XInput, which only gives four levels (empty / low / medium / full) and no charging flag.
/// </summary>
public sealed class GamepadProvider : IBatteryProvider
{
    private readonly DeviceConfig _cfg;

    private readonly BluetoothProvider? _bluetooth;

    public GamepadProvider(DeviceConfig cfg)
    {
        _cfg = cfg;
        // Optional Bluetooth mode: a Bluetooth HID gamepad is not an XInput device, so look it up by name.
        // (Without the USB id: that one is the dongle's, not a cable on the Bluetooth side.)
        if (!string.IsNullOrWhiteSpace(cfg.BluetoothName))
            _bluetooth = new BluetoothProvider(new DeviceConfig
                { Name = cfg.Name, Icon = cfg.Icon, Type = "bluetooth", BluetoothName = cfg.BluetoothName });
    }

    public string Name => _cfg.Name;

    public async Task<DeviceStatus> ReadAsync()
    {
        var local = await Task.Run(TryWindowsGamingInput);
        if (local != null) return local;

        if (!string.IsNullOrWhiteSpace(_cfg.UsbMatch))
        {
            // Dongle / cable recognised by its own USB id, so another controller is never shown under
            // this name. (The Fantech dongle and cable look like a wired Xbox 360 pad: no battery data.)
            if (await BluetoothProvider.IsUsbPresentAsync(_cfg.UsbMatch))
                return new DeviceStatus { Name = _cfg.Name, Icon = _cfg.Icon, Connected = true, NoBattery = true, Detail = "Dongle / cable" };
        }
        else if (await Task.Run(TryXInput) is { } xinput)
        {
            // No USB id configured: the first XInput controller, whatever its brand.
            return xinput;
        }

        if (_bluetooth != null)
        {
            var bt = await _bluetooth.ReadAsync();
            if (bt.Connected && bt.Percent == null && bt.ApproxLevel == null)
                return new DeviceStatus { Name = _cfg.Name, Icon = _cfg.Icon, Connected = true, NoBattery = true, Detail = "Bluetooth" };
            if (bt.Connected) return bt;
        }

        return new DeviceStatus { Name = _cfg.Name, Icon = _cfg.Icon, Connected = false, Detail = "Not connected" };
    }

    private DeviceStatus? TryWindowsGamingInput()
    {
        try
        {
            var filter = _cfg.NameContains ?? "";
            var controllers = RawGameController.RawGameControllers
                .Where(c => filter.Length == 0 || (c.DisplayName ?? "").Contains(filter, StringComparison.OrdinalIgnoreCase));

            foreach (var c in controllers)
            {
                // Wired / dongle controllers that emulate a wired Xbox 360 pad get a made-up "full" report.
                if (!c.IsWireless) continue;
                var report = c.TryGetBatteryReport();
                if (report?.RemainingCapacityInMilliwattHours is int rem &&
                    report.FullChargeCapacityInMilliwattHours is int full && full > 0)
                {
                    var pct = (int)Math.Round(100.0 * rem / full);
                    return new DeviceStatus
                    {
                        Name = _cfg.Name, Icon = _cfg.Icon, Connected = true,
                        Percent = Math.Clamp(pct, 0, 100),
                        Charging = report.Status == BatteryStatus.Charging,
                        Full = report.Status == BatteryStatus.Idle && pct >= 99,
                        Detail = "Wireless",
                    };
                }
            }
        }
        catch
        {
        }
        return null;
    }

    private DeviceStatus? TryXInput()
    {
        for (uint i = 0; i < 4; i++)
        {
            if (XInput.XInputGetState(i, out _) != 0) continue;

            if (XInput.XInputGetBatteryInformation(i, XInput.BATTERY_DEVTYPE_GAMEPAD, out var b) != 0)
                continue;

            switch (b.BatteryType)
            {
                case XInput.BATTERY_TYPE_WIRED:
                    // The Fantech dongle and its USB cable both look like the same wired Xbox 360 pad.
                    return new DeviceStatus
                    {
                        Name = _cfg.Name, Icon = _cfg.Icon, Connected = true,
                        NoBattery = true, Detail = "Dongle / cable",
                    };
                case XInput.BATTERY_TYPE_ALKALINE:
                case XInput.BATTERY_TYPE_NIMH:
                    var (level, text) = b.BatteryLevel switch
                    {
                        XInput.BATTERY_LEVEL_FULL => (100, "Full"),
                        XInput.BATTERY_LEVEL_MEDIUM => (60, "Medium"),
                        XInput.BATTERY_LEVEL_LOW => (25, "Low"),
                        _ => (5, "Empty"),
                    };
                    return new DeviceStatus
                    {
                        Name = _cfg.Name, Icon = _cfg.Icon, Connected = true,
                        ApproxLevel = level, LevelText = text,
                        Detail = "Wireless · 4 levels only",
                    };
                default:
                    return new DeviceStatus
                    {
                        Name = _cfg.Name, Icon = _cfg.Icon, Connected = true,
                        NoBattery = true, Detail = "Connected",
                    };
            }
        }
        return null;
    }

    private static class XInput
    {
        public const byte BATTERY_DEVTYPE_GAMEPAD = 0x00;
        public const byte BATTERY_TYPE_WIRED = 0x01;
        public const byte BATTERY_TYPE_ALKALINE = 0x02;
        public const byte BATTERY_TYPE_NIMH = 0x03;
        public const byte BATTERY_LEVEL_LOW = 0x01;
        public const byte BATTERY_LEVEL_MEDIUM = 0x02;
        public const byte BATTERY_LEVEL_FULL = 0x03;

        [StructLayout(LayoutKind.Sequential)]
        public struct BatteryInformation
        {
            public byte BatteryType;
            public byte BatteryLevel;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct State
        {
            public uint PacketNumber;
            public ushort Buttons;
            public byte LeftTrigger;
            public byte RightTrigger;
            public short ThumbLX, ThumbLY, ThumbRX, ThumbRY;
        }

        [DllImport("xinput1_4.dll")]
        public static extern uint XInputGetState(uint userIndex, out State state);

        [DllImport("xinput1_4.dll")]
        public static extern uint XInputGetBatteryInformation(uint userIndex, byte devType, out BatteryInformation info);
    }
}
