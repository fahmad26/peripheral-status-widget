using System;
using System.Windows;
using System.Windows.Media;
using PeripheralStatus.Core;

namespace PeripheralStatus.UI;

/// <summary>What one row of the widget shows.</summary>
public sealed class DeviceRow
{
    private static readonly Brush Green = Frozen(0x3D, 0xD6, 0x8C);
    private static readonly Brush Amber = Frozen(0xF5, 0xB7, 0x3B);
    private static readonly Brush Red = Frozen(0xF2, 0x5C, 0x54);
    private static readonly Brush Gray = Frozen(0x8A, 0x8A, 0x8E);

    public DeviceRow(DeviceStatus s)
    {
        Name = s.Name;
        Detail = s.Detail;
        IconGlyph = s.Icon switch
        {
            "headset" => "",
            "keyboard" => "",
            "gamepad" => "",
            "mouse" => "",
            "audio" => "",
            "mic" => "",
            _ => "", // generic device
        };

        int? level = s.Percent ?? s.ApproxLevel;
        ValueText = s.NoBattery && s.Connected ? ""
            : s.Percent is int p ? $"{p}%"
            : s.LevelText ?? (s.Connected ? "N/A" : "—");
        BarValue = level ?? 0;
        BarVisibility = level != null && !s.NoBattery ? Visibility.Visible : Visibility.Hidden;
        BarBrush = level switch
        {
            null => Gray,
            <= 20 => Red,
            <= 40 => Amber,
            _ => Green,
        };
        // Bar: green up to where charging started, blue for what was gained since, rest empty.
        double total = level ?? 0;
        // Once fully charged the bar is plain green again; the blue part is only for charging in progress.
        double start = s.ChargeStartLevel is int cs && s.Charging && !s.Full ? Math.Min(cs, total) : total;
        BaseWidth = new GridLength(Math.Max(start, 0.001), GridUnitType.Star);
        GainWidth = new GridLength(Math.Max(total - start, 0.001), GridUnitType.Star);
        RestWidth = new GridLength(Math.Max(100 - total, 0.001), GridUnitType.Star);
        // Green segment: round on both ends unless a blue segment follows it.
        BaseCorner = total - start > 0.5 ? new CornerRadius(3, 0, 0, 3) : new CornerRadius(3);
        GainCorner = start > 0.5 ? new CornerRadius(0, 3, 3, 0) : new CornerRadius(3);
        ChargingVisibility = s.Charging || s.Full ? Visibility.Visible : Visibility.Collapsed;
        ShimmerVisibility = s.Charging && total - start > 0.5 ? Visibility.Visible : Visibility.Collapsed;
        RowOpacity = s.Connected ? 1.0 : 0.45;
    }

    public string Name { get; }
    public string Detail { get; }
    public string IconGlyph { get; }
    public string ValueText { get; }
    public double BarValue { get; }
    public Visibility BarVisibility { get; }
    public Brush BarBrush { get; }
    public Visibility ChargingVisibility { get; }
    public Visibility ShimmerVisibility { get; }
    public GridLength BaseWidth { get; }
    public CornerRadius BaseCorner { get; }
    public CornerRadius GainCorner { get; }
    public GridLength GainWidth { get; }
    public GridLength RestWidth { get; }
    public Brush GainBrush => Blue;

    private static readonly Brush Blue = Frozen(0x4C, 0x9C, 0xFF);
    public double RowOpacity { get; }

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }
}
