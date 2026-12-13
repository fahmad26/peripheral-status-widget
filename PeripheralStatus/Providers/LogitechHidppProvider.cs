using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PeripheralStatus.Core;
using HidSharp;

namespace PeripheralStatus.Providers;

/// <summary>
/// Reads battery from a Logitech Lightspeed/Unifying receiver over HID++ 2.0.
/// Looks up the battery feature by id, so it does not depend on per-model feature indexes:
///   0x1004 Unified Battery, 0x1000 Battery Status, 0x1F20 ADC Measurement (G733 and other headsets).
/// </summary>
public sealed class LogitechHidppProvider : IBatteryProvider
{
    private const byte LongReport = 0x11;
    private const byte SoftwareId = 0x0D; // distinct from G HUB's, so we only pick up our own replies
    private static readonly byte[] DeviceIndexes = { 0xFF, 0x01, 0x02, 0x03 };

    private readonly DeviceConfig _cfg;
    private readonly int _vid;
    private readonly HashSet<int> _pids;

    // Voltage-based % jumps up while charging, so remember the last reading taken on battery.
    private int? _lastDischargePct;
    private int? _chargeEstimate;
    private DateTime? _chargeStart;
    private bool _onBattery;
    private int _chargeStartPct;
    private readonly Queue<int> _recentMv = new();
    private readonly Lazy<LogitechBatteryModel> _model;

    // Charging is estimated by time (the voltage hardly moves while charging; G HUB's own charging
    // table is flat at ~3.99 V from 7% to 100%). The "charge complete" flag then sets 100%.
    private double ChargeMinutes => _cfg.ChargeMinutes is > 0 ? _cfg.ChargeMinutes.Value : 150;

    /// <summary>Raised (on a background thread, at most every 15 s) when the receiver reports an event,
    /// such as the headset being switched on or off.</summary>
    public event Action? Changed;

    public LogitechHidppProvider(DeviceConfig cfg)
    {
        _cfg = cfg;
        _vid = int.Parse(cfg.VendorId, NumberStyles.HexNumber);
        _pids = cfg.ProductIds.Select(p => int.Parse(p, NumberStyles.HexNumber)).ToHashSet();
        var pidOrder = cfg.ProductIds.Select(p => int.Parse(p, NumberStyles.HexNumber)).ToList();
        _model = new Lazy<LogitechBatteryModel>(() => LogitechBatteryModel.Load(pidOrder));
        try
        {
            if (System.IO.File.Exists(LastPctPath) && int.TryParse(System.IO.File.ReadAllText(LastPctPath), out var v))
                _lastDischargePct = v;
        }
        catch
        {
        }
    }

    // Kept across restarts, so "was X% when plugged in" survives starting the widget while charging.
    private string LastPctPath => System.IO.Path.Combine(App.DataDir,
        "last-" + string.Concat(_cfg.Name.Where(char.IsLetterOrDigit)).ToLowerInvariant() + ".txt");

    public string Name => _cfg.Name;

    public Task<DeviceStatus> ReadAsync() => Task.Run(Read);

    private DeviceStatus Read()
    {
        List<HidDevice> candidates;
        try
        {
            candidates = DeviceList.Local.GetHidDevices(_vid)
                .Where(d => _pids.Contains(d.ProductID))
                .Where(d => SafeOutLen(d) >= 20)
                .ToList();
        }
        catch (Exception ex)
        {
            return Status(false, "HID read failed: " + ex.Message);
        }

        bool anyReceiver = DeviceList.Local.GetHidDevices(_vid).Any(d => _pids.Contains(d.ProductID));
        if (!anyReceiver) return Status(false, "Receiver not plugged in");
        if (candidates.Count == 0) return Status(false, "HID++ interface not found");

        foreach (var dev in candidates)
        {
            HidStream? stream = null;
            try
            {
                if (!dev.TryOpen(out stream)) continue;
                stream.ReadTimeout = 400;
                stream.WriteTimeout = 400;

                // The index that answered last time first, so a normal read is quick.
                foreach (var devIdx in DeviceIndexes.OrderBy(i => i == _lastIdx ? 0 : 1))
                {
                    var s = TryReadBattery(stream, dev, devIdx);
                    if (s != null) { _lastIdx = devIdx; return s; }
                }
            }
            catch
            {
                // try the next interface
            }
            finally
            {
                stream?.Dispose();
            }
        }

        return Status(false, "Off or out of range");
    }

    private byte _lastIdx = 0xFF;

    private DeviceStatus? TryReadBattery(HidStream stream, HidDevice dev, byte devIdx)
    {
        // 0x1004 Unified Battery: get_status (fn 1)
        var idx = GetFeatureIndex(stream, dev, devIdx, 0x1004, out bool answered);
        // Nothing answers at this index (headset off, or no device there): don't wait for the
        // other two feature lookups to time out as well.
        if (!answered) return null;
        if (idx is > 0)
        {
            var r = Request(stream, dev, devIdx, idx.Value, 1, out _);
            if (r != null)
            {
                int pct = r[4];
                int charge = r[6];
                return Battery(pct, charging: charge is 1 or 2, full: charge == 3, "Wireless");
            }
        }

        // 0x1000 Battery Status: get_level_status (fn 0)
        idx = GetFeatureIndex(stream, dev, devIdx, 0x1000, out _);
        if (idx is > 0)
        {
            var r = Request(stream, dev, devIdx, idx.Value, 0, out _);
            if (r != null)
            {
                int pct = r[4];
                int st = r[6];
                return Battery(pct, charging: st is 1 or 2 or 4, full: st == 3, "Wireless");
            }
        }

        // 0x1F20 ADC Measurement: voltage in mV + flags.
        //   bit0 = reading valid, bit1 = on USB power, bit2 = charge complete
        //   (bit2 seen set together with bit1 exactly when G HUB shows 100% on the cable).
        idx = GetFeatureIndex(stream, dev, devIdx, 0x1F20, out _);
        if (idx is > 0)
        {
            var r = Request(stream, dev, devIdx, idx.Value, 0, out _);
            if (r != null)
            {
                int mv = (r[4] << 8) | r[5];
                int flags = r[6];
                if ((flags & 0x01) == 0 || mv == 0) return null;
                bool usbPower = (flags & 0x02) != 0;
                bool complete = (flags & 0x04) != 0;

                if (!usbPower)
                {
                    _chargeEstimate = null;
                    _chargeStart = null;

                    // The curve is flat (about 1% per mV), so average the last few readings
                    // and don't let noise push the % back up while running on battery.
                    _recentMv.Enqueue(mv);
                    while (_recentMv.Count > 3) _recentMv.Dequeue();
                    int avgMv = (int)Math.Round(_recentMv.Average());
                    int pct = _model.Value.Percent(avgMv);
                    if (_onBattery && _lastDischargePct is int prevPct && pct > prevPct && pct - prevPct < 10)
                        pct = prevPct;
                    _onBattery = true;

                    if (_lastDischargePct != pct)
                    {
                        _lastDischargePct = pct;
                        try { System.IO.File.WriteAllText(LastPctPath, pct.ToString()); } catch { }
                    }
                    return Battery(pct, charging: false, full: false, "Wireless");
                }

                _onBattery = false;
                _recentMv.Clear();

                if (complete)
                {
                    // Charging finished; the headset now runs from USB, so the voltage says nothing.
                    _chargeEstimate = 100;
                    return new DeviceStatus
                    {
                        Name = _cfg.Name, Icon = _cfg.Icon, Connected = true,
                        Percent = 100, Full = true,
                        ChargeStartLevel = _lastDischargePct,
                        Detail = _lastDischargePct is int s0 ? $"Fully charged · was {s0}%" : "Fully charged",
                    };
                }

                // Charging: estimate by time since plugging in, from the last on-battery %.
                // Never goes backwards; 100% only comes from the "charge complete" flag.
                if (_chargeStart == null)
                {
                    _chargeStart = DateTime.Now;
                    _chargeStartPct = _chargeEstimate ?? _lastDischargePct ?? 0;
                }
                double minutes = (DateTime.Now - _chargeStart.Value).TotalMinutes;
                int est = (int)Math.Floor(_chargeStartPct + minutes / ChargeMinutes * 100);
                if (_chargeEstimate is int prev) est = Math.Max(est, prev);
                est = Math.Clamp(est, 0, 99);
                _chargeEstimate = est;
                return new DeviceStatus
                {
                    Name = _cfg.Name, Icon = _cfg.Icon, Connected = true,
                    ApproxLevel = est,
                    LevelText = $"~{est}%",
                    Charging = true,
                    PercentReliable = false,
                    ChargeStartLevel = _lastDischargePct,
                    Detail = _lastDischargePct is int s1 ? $"Charging · was {s1}%" : "Charging",
                };
            }
        }

        return null;
    }

    private DeviceStatus Battery(int pct, bool charging, bool full, string detail) => new()
    {
        Name = _cfg.Name,
        Icon = _cfg.Icon,
        Connected = true,
        Percent = Math.Clamp(pct, 0, 100),
        Charging = charging,
        Full = full,
        Detail = detail,
    };

    private DeviceStatus Status(bool connected, string detail) => new()
    {
        Name = _cfg.Name,
        Icon = _cfg.Icon,
        Connected = connected,
        Detail = detail,
    };

    /// <summary>Listens on every HID++ collection of the receiver for unsolicited reports.</summary>
    public void StartWatching()
    {
        var t = new Thread(WatchLoop) { IsBackground = true, Name = "hidpp-watch" };
        t.Start();
    }

    private long _lastFireTicks;

    private void WatchLoop()
    {
        while (true)
        {
            try
            {
                var devices = DeviceList.Local.GetHidDevices(_vid)
                    .Where(d => _pids.Contains(d.ProductID) && SafeOutLen(d) >= 7)
                    .ToList();
                if (devices.Count == 0)
                {
                    Thread.Sleep(3000);
                    continue;
                }

                // One reader per collection: connection notices come on the short (7-byte) one,
                // feature events on the long (20-byte) one. When one ends (receiver unplugged), stop
                // them all before starting over, so readers never pile up.
                using var stop = new CancellationTokenSource();
                var readers = devices.Select(d => Task.Run(() => Listen(d, stop.Token))).ToArray();
                Task.WaitAny(readers);
                stop.Cancel();
                Task.WaitAll(readers, TimeSpan.FromSeconds(10));
            }
            catch
            {
            }
            Thread.Sleep(3000);
        }
    }

    private void Listen(HidDevice dev, CancellationToken stop)
    {
        try { ListenCore(dev, stop); }
        catch
        {
            // Receiver unplugged or the collection can't be opened: expected, nothing to log.
        }
    }

    private void ListenCore(HidDevice dev, CancellationToken stop)
    {
        using var s = dev.Open();
        s.ReadTimeout = 2000;
        var buf = new byte[Math.Max(dev.GetMaxInputReportLength(), 20)];
        while (!stop.IsCancellationRequested)
        {
            int n;
            try { n = s.Read(buf, 0, buf.Length); }
            catch (TimeoutException) { continue; }
            if (n < 4) continue;

            bool connection = buf[2] == 0x41;                                   // HID++ 1.0 device connection
            bool featureEvent = buf[0] == LongReport && buf[2] != 0xFF && (buf[3] & 0x0F) == 0; // HID++ 2.0 event (swid 0)
            if (!connection && !featureEvent) continue;

            long now = DateTime.UtcNow.Ticks;
            if (now - Interlocked.Read(ref _lastFireTicks) < TimeSpan.FromSeconds(15).Ticks) continue;
            Interlocked.Exchange(ref _lastFireTicks, now);
            Changed?.Invoke();
        }
    }

    private static int SafeOutLen(HidDevice d)
    {
        try { return d.GetMaxOutputReportLength(); } catch { return 0; }
    }

    private static byte? GetFeatureIndex(HidStream s, HidDevice d, byte devIdx, ushort featureId, out bool answered)
    {
        // Root feature (index 0), function 0 = getFeature(featureId)
        var r = Request(s, d, devIdx, 0x00, 0, out answered, (byte)(featureId >> 8), (byte)(featureId & 0xFF));
        return r?[4];
    }

    /// <summary>Sends one HID++ 2.0 request. <paramref name="answered"/> is false when nothing replied
    /// at all (timeout), true for a reply or an error reply.</summary>
    private static byte[]? Request(HidStream s, HidDevice d, byte devIdx, byte featureIndex, byte function,
        out bool answered, params byte[] args)
    {
        answered = false;
        var buf = new byte[20];
        buf[0] = LongReport;
        buf[1] = devIdx;
        buf[2] = featureIndex;
        buf[3] = (byte)((function << 4) | SoftwareId);
        Array.Copy(args, 0, buf, 4, Math.Min(args.Length, 16));
        s.Write(buf);

        int inLen = Math.Max(d.GetMaxInputReportLength(), 20);
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 800)
        {
            var rx = new byte[inLen];
            int n;
            try { n = s.Read(rx, 0, rx.Length); }
            catch (TimeoutException) { return null; }
            if (n < 7) continue;
            if (rx[1] != devIdx) continue;

            // HID++ 2.0 error: [0x11, dev, 0xFF, featIdx, fn|swid, err]
            if (rx[2] == 0xFF && rx[3] == featureIndex && rx[4] == buf[3]) { answered = true; return null; }
            // HID++ 1.0 error (e.g. device not paired/off): [0x10, dev, 0x8F, ...]
            if (rx[2] == 0x8F && rx[3] == featureIndex) { answered = true; return null; }

            if (rx[0] == LongReport && rx[2] == featureIndex && rx[3] == buf[3]) { answered = true; return rx; }
        }
        return null;
    }
}
