using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace PeripheralStatus.Providers;

/// <summary>
/// Voltage → % for Logitech devices that only report battery voltage (HID++ 0x1F20).
/// Uses the same discharge model G HUB uses: its power model file battery_&lt;pid&gt;.xml
/// (C:\ProgramData\LGHUB\depots\...\&lt;device&gt;_&lt;pid&gt;\battery_&lt;pid&gt;.xml), which lists the
/// cell voltage against energy used. % left = 1 - used / total. When G HUB is not installed,
/// a copy of the G733 (receiver 0AFE) curve built into the app is used.
/// </summary>
public sealed class LogitechBatteryModel
{
    // (mV, % left), highest voltage first.
    private readonly (int mv, double pct)[] _discharge;

    public string Source { get; }

    private LogitechBatteryModel((int, double)[] discharge, string source)
    {
        _discharge = discharge;
        Source = source;
    }

    public int Percent(int mv)
    {
        var t = _discharge;
        if (mv >= t[0].mv) return 100;
        for (int i = 1; i < t.Length; i++)
        {
            if (mv >= t[i].mv)
            {
                var (hiMv, hiPct) = t[i - 1];
                var (loMv, loPct) = t[i];
                double p = loPct + (double)(mv - loMv) / (hiMv - loMv) * (hiPct - loPct);
                return (int)Math.Round(Math.Clamp(p, 0, 100));
            }
        }
        return 0;
    }

    public static LogitechBatteryModel Load(IEnumerable<int> productIds)
    {
        foreach (var pid in productIds)
        {
            var model = TryLoadFromGHub(pid);
            if (model != null) return model;
        }
        return new LogitechBatteryModel(G733Discharge, "built-in G733 curve");
    }

    private static LogitechBatteryModel? TryLoadFromGHub(int pid)
    {
        try
        {
            var depots = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "LGHUB", "depots");
            if (!Directory.Exists(depots)) return null;
            var name = $"battery_{pid:x4}.xml";
            var file = Directory.EnumerateFiles(depots, name, SearchOption.AllDirectories).FirstOrDefault();
            if (file == null) return null;

            var cdata = XDocument.Load(file).Descendants("discharge").FirstOrDefault()?.Value;
            if (string.IsNullOrWhiteSpace(cdata)) return null;

            // Rows: time (min), voltage (V), energy used (mWh)
            var rows = cdata.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(l => l.Split(','))
                .Where(p => p.Length >= 3)
                .Select(p => (v: double.Parse(p[1], CultureInfo.InvariantCulture), e: double.Parse(p[2], CultureInfo.InvariantCulture)))
                .ToList();
            if (rows.Count < 5) return null;

            double total = rows[^1].e;
            var points = new List<(int, double)>();
            int last = int.MaxValue;
            foreach (var (v, e) in rows)
            {
                int mv = (int)Math.Round(v * 1000);
                if (mv >= last) continue; // keep the first (fullest) row for each millivolt
                points.Add((mv, 100.0 * (1 - e / total)));
                last = mv;
            }
            // The first row is already ~24 min into the discharge; anything at or above it is full.
            points[0] = (points[0].Item1, 100);
            return new LogitechBatteryModel(points.ToArray(), "G HUB " + name);
        }
        catch
        {
            return null;
        }
    }

    // From G HUB's battery_0afe.xml (Logitech G733), sampled per millivolt.
    private static readonly (int, double)[] G733Discharge =
    {
        (3871, 100), (3868, 99.1), (3865, 98.6), (3862, 98.2), (3860, 97.7), (3859, 97.3), (3856, 96.8), (3855, 96.4),
        (3853, 95.9), (3852, 95.5), (3850, 95), (3849, 94.6), (3847, 94.1), (3846, 93.7), (3845, 93.2), (3843, 92.8),
        (3842, 92.3), (3841, 91.9), (3840, 91.4), (3839, 91), (3838, 90.6), (3836, 90.1), (3835, 89.7), (3834, 89.2),
        (3833, 88.8), (3832, 88.3), (3831, 87.9), (3830, 87.4), (3829, 87), (3828, 86.5), (3827, 86.1), (3826, 85.6),
        (3825, 85.2), (3824, 84.7), (3823, 84.3), (3822, 83.9), (3821, 83.4), (3820, 83), (3819, 82.5), (3818, 82.1),
        (3817, 81.6), (3816, 81.2), (3815, 80.2), (3814, 79.8), (3813, 79.3), (3812, 78.9), (3811, 78.4), (3810, 78),
        (3809, 77.1), (3808, 76.6), (3807, 76.2), (3806, 75.3), (3805, 74.8), (3804, 74.4), (3803, 73.9), (3802, 73),
        (3801, 72.6), (3800, 72.1), (3799, 71.2), (3798, 70.8), (3797, 69.9), (3796, 69.5), (3795, 68.6), (3794, 68.1),
        (3793, 67.2), (3792, 66.8), (3791, 65.9), (3790, 65.4), (3789, 64.5), (3788, 63.6), (3787, 62.7), (3786, 62.3),
        (3785, 61.4), (3784, 60.9), (3783, 60), (3782, 59.2), (3781, 58.3), (3780, 57.4), (3779, 56.9), (3778, 56),
        (3777, 55.1), (3776, 54.7), (3775, 53.8), (3774, 52.9), (3773, 52.5), (3772, 52), (3771, 51.6), (3769, 50.7),
        (3767, 49.8), (3766, 49.3), (3765, 48.9), (3763, 48.4), (3762, 48), (3761, 47.5), (3760, 47.1), (3759, 46.6),
        (3758, 46.2), (3757, 45.8), (3756, 45.3), (3755, 44.9), (3754, 44.4), (3753, 43.5), (3752, 43.1), (3751, 42.6),
        (3750, 42.2), (3749, 41.7), (3748, 41.3), (3747, 40.9), (3746, 40.4), (3745, 40), (3744, 39.5), (3743, 39.1),
        (3742, 38.6), (3741, 38.2), (3740, 37.3), (3739, 36.8), (3738, 36), (3737, 35.5), (3736, 35.1), (3735, 34.2),
        (3734, 33.7), (3733, 33.3), (3732, 32.8), (3731, 32.4), (3730, 32), (3729, 31.5), (3728, 31.1), (3727, 30.6),
        (3725, 30.2), (3724, 29.7), (3722, 29.3), (3721, 28.8), (3719, 28.4), (3718, 28), (3716, 27.5), (3715, 27.1),
        (3714, 26.6), (3712, 26.2), (3711, 25.7), (3710, 25.3), (3708, 24.9), (3707, 24.4), (3705, 24), (3704, 23.5),
        (3702, 23.1), (3700, 22.6), (3698, 22.2), (3696, 21.7), (3694, 21.3), (3692, 20.8), (3690, 20.4), (3688, 19.9),
        (3687, 19.5), (3686, 19), (3685, 18.2), (3684, 16.8), (3683, 15.5), (3682, 13.7), (3681, 12.4), (3680, 11.5),
        (3679, 11.1), (3678, 10.2), (3677, 9.7), (3676, 9.3), (3675, 8.8), (3673, 8.4), (3671, 8), (3668, 7.5),
        (3664, 7.1), (3658, 6.6), (3650, 6.2), (3642, 5.7), (3632, 5.3), (3623, 4.9), (3613, 4.4), (3602, 4),
        (3591, 3.5), (3578, 3.1), (3566, 2.7), (3552, 2.2), (3537, 1.8), (3520, 1.3), (3502, 0.9), (3483, 0.5),
        (3462, 0),
    };
}
