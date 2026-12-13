using System;
using System.Threading.Tasks;

namespace PeripheralStatus.Core;

/// <summary>
/// Runs one kind of read with a time limit and never two at once: if the previous read is still
/// running (it took too long), the next refresh waits on that same read instead of starting another.
/// A read that times out or fails is written to error.log and the last good result is used.
/// Only used from the UI thread.
/// </summary>
public sealed class ReadGuard<T> where T : class
{
    private readonly string _what;
    private readonly Func<Task<T>> _read;
    private readonly TimeSpan _limit;
    private Task<T>? _running;
    private T? _last;
    private bool _timeoutLogged;

    public ReadGuard(string what, Func<Task<T>> read, TimeSpan limit)
    {
        _what = what;
        _read = read;
        _limit = limit;
    }

    /// <summary>Returns the fresh result, or the last good one (or <paramref name="fallback"/>) on timeout / error.</summary>
    public async Task<T> ReadAsync(Func<T> fallback)
    {
        if (_running == null || _running.IsCompleted)
        {
            try { _running = _read(); }
            catch (Exception ex) { _running = Task.FromException<T>(ex); }
        }

        var running = _running;
        var done = await Task.WhenAny(running, Task.Delay(_limit));
        if (done != running)
        {
            // Log once per stuck read, not on every refresh that waits for it.
            if (!_timeoutLogged) App.LogError(new TimeoutException($"{_what}: read took longer than {_limit.TotalSeconds:0} s"));
            _timeoutLogged = true;
            _ = running.ContinueWith(t => { _ = t.Exception; _timeoutLogged = false; }, TaskScheduler.Default);
            return _last ?? fallback();
        }

        try
        {
            _last = await running;
            return _last;
        }
        catch (Exception ex)
        {
            App.LogError(new Exception($"{_what}: read failed", ex));
            return _last ?? fallback();
        }
    }
}
