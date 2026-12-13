using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace PeripheralStatus.Core;

/// <summary>Result of reading one device.</summary>
public sealed class DeviceStatus
{
    public string Name { get; init; } = "";
    public string Icon { get; init; } = "device";
    public bool Connected { get; init; }

    /// <summary>Exact percentage, when the device reports one.</summary>
    public int? Percent { get; init; }

    /// <summary>Coarse level (0-100) for devices that only report buckets (XInput).</summary>
    public int? ApproxLevel { get; init; }

    /// <summary>Text shown instead of a percentage, such as "Sedang".</summary>
    public string? LevelText { get; init; }

    public bool Charging { get; init; }
    public bool Full { get; init; }

    /// <summary>The device sends no battery data at all: show only how it is connected (no value, no bar).</summary>
    public bool NoBattery { get; init; }

    /// <summary>False when the % may be made up (e.g. a firmware value that never changes),
    /// so it is not used for "fully charged" notices.</summary>
    public bool PercentReliable { get; init; } = true;

    /// <summary>Level when charging started; the bar shows it green and the gain since then blue.</summary>
    public int? ChargeStartLevel { get; init; }

    /// <summary>Second line, such as "Bluetooth" or "Receiver not plugged in".</summary>
    public string Detail { get; init; } = "";
}

public interface IBatteryProvider
{
    string Name { get; }
    Task<DeviceStatus> ReadAsync();
}

public sealed class DeviceConfig
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public string Icon { get; set; } = "device";

    // logitech-hidpp
    public string VendorId { get; set; } = "046D";
    public List<string> ProductIds { get; set; } = new();

    /// <summary>Roughly how long a full charge takes, for the % shown while charging (default 150).</summary>
    public double? ChargeMinutes { get; set; }

    // bluetooth
    public string? BluetoothName { get; set; }
    public string? UsbMatch { get; set; }

    /// <summary>The device only reports a few battery steps: show High / Medium / Low instead of a %.</summary>
    public bool Stepped { get; set; }

    // gamepad
    public string? NameContains { get; set; }
}

public sealed class AppConfig
{
    public int RefreshSeconds { get; set; } = 30;
    public int LowBatteryPercent { get; set; } = 20;
    public List<DeviceConfig> Devices { get; set; } = new();
}

public sealed class UserSettings
{
    public bool Topmost { get; set; } = true;
    public bool StartHidden { get; set; }
    public double? Left { get; set; }
    public double? Top { get; set; }
    /// <summary>Bottom edge of a dragged widget: the widget grows upward from it as devices connect.</summary>
    public double? Bottom { get; set; }
    /// <summary>Devices (by name) hidden from the widget from the tray menu, even while connected.</summary>
    public List<string> HiddenDevices { get; set; } = new();
}

[JsonSerializable(typeof(AppConfig))]
[JsonSerializable(typeof(UserSettings))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true)]
internal partial class JsonCtx : JsonSerializerContext { }
