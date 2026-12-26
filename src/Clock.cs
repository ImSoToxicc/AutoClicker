using System.Diagnostics;
using Microsoft.Win32.SafeHandles;

namespace AutoClicker;

/// <summary>
/// Precise (sub-millisecond), cancellable pauses. Each pause starts from the planned end of the previous one,
/// so small delays do not add up over a long macro.
/// </summary>
public sealed class Clock : IDisposable
{
    sealed class Timer : WaitHandle
    {
        public Timer()
        {
            var h = Native.CreateWaitableTimerExW(0, 0, 2, 0x1F0003); // high resolution
            if (h == 0) h = Native.CreateWaitableTimerExW(0, 0, 0, 0x1F0003);
            SafeWaitHandle = new SafeWaitHandle(h, true);
        }
        public void Set(double ms)
        {
            long due = -(long)(ms * 10_000);
            Native.SetWaitableTimer(SafeWaitHandle.DangerousGetHandle(), ref due, 0, 0, 0, false);
        }
    }

    readonly CancellationToken _ct;
    readonly Timer _timer = new();
    readonly WaitHandle[] _handles;
    readonly Stopwatch _watch = Stopwatch.StartNew();
    double _due;

    public Clock(CancellationToken ct) { _ct = ct; _handles = [ct.WaitHandle, _timer]; }

    public double Now => _watch.Elapsed.TotalMilliseconds;

    public void Reset() => _due = Now;

    public void Pause(double ms)
    {
        _ct.ThrowIfCancellationRequested();
        if (ms <= 0) return;
        _due = Math.Max(_due, Now - 50) + ms;
        while (_due - Now is var left && left > 1)
        {
            _timer.Set(left - 0.6);
            WaitHandle.WaitAny(_handles);
            _ct.ThrowIfCancellationRequested();
        }
        while (Now < _due) Thread.SpinWait(20);
    }

    public void Dispose() => _timer.Dispose();
}
