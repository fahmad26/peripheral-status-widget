using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;

namespace PeripheralStatus.Core;

/// <summary>
/// Raises <see cref="Changed"/> as soon as a paired Bluetooth device (classic or LE) connects or
/// disconnects. Windows often sends no device-arrival message for this (the device stays installed,
/// only its "connected" flag changes), so without this the widget would only notice at the next
/// timed refresh. Read-only: it watches Windows' own device list and never talks to a device.
/// </summary>
public sealed class BluetoothConnectionWatcher : IDisposable
{
    private const string IsConnectedKey = "System.Devices.Aep.IsConnected";
    private const string Paired = " AND System.Devices.Aep.IsPaired:=System.StructuredQueryType.Boolean#True";
    private static readonly string[] Selectors =
    {
        "System.Devices.Aep.ProtocolId:=\"{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}\"" + Paired, // Bluetooth classic
        "System.Devices.Aep.ProtocolId:=\"{bb7bb05e-5972-42b5-94fc-76eaa7084d49}\"" + Paired, // Bluetooth LE
    };

    private readonly List<DeviceWatcher> _watchers = new();
    private readonly ConcurrentDictionary<string, bool> _connected = new();
    private readonly ConcurrentDictionary<string, string> _names = new();
    private volatile bool _disposed;

    /// <summary>The device's name and whether it is now connected. Raised on a thread-pool thread.</summary>
    public event Action<string, bool>? Changed;

    public BluetoothConnectionWatcher()
    {
        foreach (var selector in Selectors)
        {
            try
            {
                var w = DeviceInformation.CreateWatcher(selector, new[] { IsConnectedKey }, DeviceInformationKind.AssociationEndpoint);
                w.Added += (_, info) =>
                {
                    _connected[info.Id] = IsConnected(info.Properties);
                    _names[info.Id] = info.Name;
                };
                w.Updated += (_, update) =>
                {
                    if (!update.Properties.TryGetValue(IsConnectedKey, out var v) || v is not bool now) return;
                    bool known = _connected.TryGetValue(update.Id, out var before);
                    _connected[update.Id] = now;
                    if (!known || before != now) Changed?.Invoke(_names.TryGetValue(update.Id, out var n) ? n : "(unknown)", now);
                };
                w.Removed += (_, update) => { _connected.TryRemove(update.Id, out bool _); _names.TryRemove(update.Id, out string? _); };
                // The watcher stops if the Bluetooth service restarts or the radio goes away: start it again.
                w.Stopped += async (s, _) =>
                {
                    if (_disposed || s.Status != DeviceWatcherStatus.Aborted) return;
                    await Task.Delay(TimeSpan.FromSeconds(30));
                    if (!_disposed) try { s.Start(); } catch { }
                };
                w.Start();
                _watchers.Add(w);
            }
            catch (Exception ex)
            {
                App.LogError(ex);
            }
        }
    }

    private static bool IsConnected(IReadOnlyDictionary<string, object> props)
        => props.TryGetValue(IsConnectedKey, out var v) && v is true;

    public void Dispose()
    {
        _disposed = true;
        foreach (var w in _watchers)
        {
            try
            {
                if (w.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) w.Stop();
            }
            catch { }
        }
        _watchers.Clear();
    }
}
