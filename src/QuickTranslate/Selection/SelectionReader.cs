using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace QuickTranslate;

public sealed record SelectionSnapshot(nint Window, int ProcessId, string Identity, string RawText,
    Rect Bounds, Rect Anchor, string? Warning, string PreparedText)
{
    // Optional reference for local disambiguation. Separate from the source and selection identity.
    public string? Context { get; init; }
}

public sealed class SelectionReader : IDisposable
{
    // One MTA owns every UIA object. Timing out stops the wait, not an in-flight provider call.
    private readonly object _gate = new();
    private Work? _pending;
    private Work? _active;
    private bool _disposed;

    private sealed record Work(nint Window, int Pid, Point Point, CancellationToken Token, bool NewGesture, bool WithContext, Point? DragStart)
    {
        public SelectionSnapshot? SelectionOnly;
        public readonly TaskCompletionSource<SelectionSnapshot?> Result =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Live => !Token.IsCancellationRequested && !Result.Task.IsCompleted &&
                            NativeSelection.IsForeground(Window, Pid);
    }

    public SelectionReader()
    {
        var worker = new Thread(Run) { IsBackground = true, Name = "UIA selection reader" };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
    }

    public static bool IsEnglishCandidate(string text) => SelectionText.IsCandidate(text);

    public Task<SelectionSnapshot?> ReadAsync(nint sourceWindow, Point screenPoint, CancellationToken token,
        Point? dragStart = null, bool newGesture = true)
        => ReadCoreAsync(sourceWindow, screenPoint, token, false, dragStart, newGesture);

    public Task<SelectionSnapshot?> ReadWithContextAsync(nint sourceWindow, Point screenPoint, CancellationToken token, Point? dragStart = null)
        => ReadCoreAsync(sourceWindow, screenPoint, token, true, dragStart, false);

    private async Task<SelectionSnapshot?> ReadCoreAsync(nint sourceWindow, Point screenPoint,
        CancellationToken token, bool withContext, Point? dragStart, bool newGesture)
    {
        int pid = NativeSelection.Pid(sourceWindow);
        if (pid == 0 || pid == Environment.ProcessId || token.IsCancellationRequested ||
            !NativeSelection.IsForeground(sourceWindow, pid)) return null;
        Work work;
        lock (_gate)
        {
            if (_disposed) return null;
            _active?.Result.TrySetResult(null);
            _pending?.Result.TrySetResult(null);
            work = new Work(sourceWindow, pid, screenPoint, token, newGesture, withContext, dragStart);
            _pending = work;
            Monitor.Pulse(_gate);
        }
        try
        {
            // A newly selected browser tab can be cold even if its process ID is unchanged.
            int ms = work.NewGesture ? 650 : 240;
            var snapshot = await work.Result.Task.WaitAsync(TimeSpan.FromMilliseconds(ms), token)
                .ConfigureAwait(false);
            return !token.IsCancellationRequested && NativeSelection.IsForeground(sourceWindow, pid) ? snapshot : null;
        }
        catch (Exception error) when (error is TimeoutException or OperationCanceledException)
        {
            SelectionTrace.Mark(error is TimeoutException ? "ReaderTimeout" : "Cancelled");
            // Optional COM probes can block. Retain only the verified selection on timeout,
            // never on cancellation, supersession, disposal or foreground changes.
            if (work.Result.TrySetResult(null) && error is TimeoutException &&
                !token.IsCancellationRequested && NativeSelection.IsForeground(sourceWindow, pid))
                return Volatile.Read(ref work.SelectionOnly);
            return null;
        }
    }

    private void Run()
    {
        while (true)
        {
            Work work;
            lock (_gate)
            {
                while (_pending is null && !_disposed) Monitor.Wait(_gate);
                if (_disposed) return;
                _active = work = _pending!;
                _pending = null;
            }
            try
            {
                if (work.Live) Probe(work);
            }
            catch (Exception)
            {
                SelectionTrace.Mark("ProviderError");
                // Providers can disappear, revoke access or return malformed ranges mid-query.
                // Never propagate provider messages (which may themselves contain user data).
            }
            finally
            {
                work.Result.TrySetResult(null);
                lock (_gate) _active = null;
            }
        }
    }

    private static void Probe(Work work)
    {
        using var process = Process.GetProcessById(work.Pid);
        string app = process.ProcessName.ToLowerInvariant();
        bool browser = app is "chrome" or "msedge" or "brave";
        int attempts = browser ? (work.NewGesture ? 4 : 2) : 1;
        for (int attempt = 0; attempt < attempts && work.Live; attempt++)
        {
            // Wake promptly if a newer gesture replaces this one. Read the fast path just once.
            if (attempt > 0 && work.Result.Task.Wait(45 * attempt)) return;
            if (!work.Live) return;
            try
            {
                var result = SelectionProvider.Read(work.Window, work.Pid, work.Point, app,
                    () => work.Live, out bool retry,
                    work.WithContext ? snapshot => Volatile.Write(ref work.SelectionOnly, snapshot) : null,
                    work.DragStart);
                if (result != null)
                {
                    if (work.NewGesture) SelectionTrace.Mark("RangeFound");
                    if (work.Live) work.Result.TrySetResult(result);
                    return;
                }
                SelectionTrace.Mark(retry ? "WaitForProvider" : "NoRange");
                if (!retry) return;
            }
            catch (Exception ex) when (ex is COMException or System.Windows.Automation.ElementNotAvailableException)
            {
                SelectionTrace.Mark("TransientError");
                // A replacement browser document may not have a provider until the next frame.
            }
        }
    }

    public static bool Same(SelectionSnapshot a, SelectionSnapshot b)
    {
        if (a.Window != b.Window || a.ProcessId != b.ProcessId || a.Identity != b.Identity ||
            a.RawText != b.RawText || a.PreparedText != b.PreparedText || a.Warning != b.Warning)
            return false;
        double margin = 4 * NativeSelection.Scale(a.Window);
        bool Near(Rect x, Rect y) =>
            Math.Abs(x.Left - y.Left) <= margin && Math.Abs(x.Top - y.Top) <= margin &&
            Math.Abs(x.Right - y.Right) <= margin && Math.Abs(x.Bottom - y.Bottom) <= margin;
        return Near(a.Bounds, b.Bounds) && Near(a.Anchor, b.Anchor);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _pending?.Result.TrySetResult(null);
            _active?.Result.TrySetResult(null);
            _pending = null;
            Monitor.Pulse(_gate);
        }
    }
}
