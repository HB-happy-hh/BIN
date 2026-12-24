using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace QuickTranslate;

internal static class Desktop
{
    [StructLayout(LayoutKind.Sequential)]
    public struct XY { public int X, Y; public readonly Point Point => new(X, Y); }
    [DllImport("user32")] internal static extern nint GetForegroundWindow();
    [DllImport("user32")] internal static extern nint WindowFromPoint(XY position);
    [DllImport("user32")] internal static extern nint GetAncestor(nint window, uint flag);
    [DllImport("user32")] internal static extern uint GetWindowThreadProcessId(nint hwnd, out uint id);
    [DllImport("user32")] internal static extern bool GetCursorPos(out XY position);
    [DllImport("user32")] internal static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] internal static extern uint GetDoubleClickTime();
    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowBounds { public int Left, Top, Right, Bottom; }
    [DllImport("user32")] internal static extern bool GetWindowRect(nint hwnd, out WindowBounds rect);
    [DllImport("user32")] internal static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32", EntryPoint = "GetWindowLongPtrW")] internal static extern nint GetStyle(nint window, int index);
    [DllImport("user32", EntryPoint = "SetWindowLongPtrW")] internal static extern nint SetStyle(nint window, int index, nint value);
    [DllImport("user32")] internal static extern nint MonitorFromPoint(XY position, uint flags);
    [DllImport("shcore")] private static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);
    [DllImport("user32")] internal static extern bool SetForegroundWindow(nint hwnd);
    internal static bool IsMine(nint window)
    {
        GetWindowThreadProcessId(window, out uint id);
        return id == Environment.ProcessId;
    }

    internal static XY ToXY(Point p) => new() { X = (int)Math.Round(p.X), Y = (int)Math.Round(p.Y) };
    internal static double Scale(Point p) =>
        GetDpiForMonitor(MonitorFromPoint(ToXY(p), 2), 0, out var dpi, out _) == 0 ? dpi / 96d : 1;
}

// Mouse edges only. Never consume the original application's input.
internal sealed class InputMonitor : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RawDevice { internal ushort Page, Usage; internal uint Flags; internal nint Target; }
    [DllImport("user32", SetLastError = true)] private static extern bool RegisterRawInputDevices(RawDevice[] devices, uint count, uint size);
    [DllImport("user32")] private static extern uint GetRawInputData(nint h, uint command, nint data, ref uint size, uint headerSize);
    private delegate void ForegroundCallback(nint hook, uint evt, nint hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32")] private static extern nint SetWinEventHook(uint first, uint last, nint dll, ForegroundCallback callback, uint pid, uint thread, uint flags);
    [DllImport("user32")] private static extern bool UnhookWinEvent(nint hook);
    private readonly ForegroundCallback callback;
    private nint hook;

    private readonly HwndSource source;
    private readonly DispatcherTimer timer;
    private readonly nint buffer = Marshal.AllocHGlobal(96);
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private bool ready, drag, twice, esc, disposed;
    private Point first, last;
    private nint window, lastWindow;
    private long previous = -10000;
    internal event Action? EscapePressed;
    internal event Action? OutsideInput;
    internal event Action<nint, Point, Point>? Selected;
    internal event Action? Pulse;
    internal event Action<nint>? ForegroundChanged;
    internal event Action<Point, bool>? OverlayPointer;
    internal bool DraggingOverlay { get; set; }
    internal bool SizingHome { get; set; }
    internal bool Watching { get; set; }
    internal InputMonitor()
    {
        callback = (_, _, window, _, _, _, _) => { if (ready && window != 0) ForegroundChanged?.Invoke(window); };
        source = new HwndSource(new HwndSourceParameters("QuickTranslate.Input") { WindowStyle = 0, Width = 0, Height = 0, ParentWindow = (nint)(-3) });
        source.AddHook(OnMessage);
        timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(55) };
        timer.Tick += Tick;
    }
    internal bool Enable(bool on)
    {
        if (ready == on) return true;
        RawDevice d = new() { Page = 1, Usage = 2, Flags = on ? 0x100u : 1u, Target = on ? source.Handle : 0 };
        bool success = RegisterRawInputDevices([d], 1, (uint)Marshal.SizeOf<RawDevice>());
        ready = on && success;
        SelectionTrace.Mark(ready ? "Listening" : "Stopped");
        drag = twice = false;
        previous = -10000;
        if (ready)
        {
            hook = SetWinEventHook(3, 3, 0, callback, 0, 0, 0);
            timer.Start();
        }
        else
        {
            if (hook != 0) { UnhookWinEvent(hook); hook = 0; }
            timer.Stop();
        }
        return success;
    }
    private void Tick(object? sender, EventArgs e)
    {
        if (!Watching) { esc = false; return; }
        var pressed = Desktop.GetAsyncKeyState(27) < 0;
        if (pressed && !esc) EscapePressed?.Invoke();
        esc = pressed;
        // A release over a different desktop or an application that takes
        // capture may not produce a matching button-up in this process.
        if (DraggingOverlay && Desktop.GetAsyncKeyState(System.Windows.Forms.SystemInformation.MouseButtonsSwapped ? 2 : 1) >= 0 &&
            Desktop.GetCursorPos(out var pointer))
            OverlayPointer?.Invoke(pointer.Point, true);
        Pulse?.Invoke();
    }
    private nint OnMessage(nint hwnd, int msg, nint wp, nint lp, ref bool handled)
    {
        if (!ready || msg != 0xff || SizingHome) return 0;
        uint size = 96;
        const uint header = 24; // RAWINPUTHEADER on win-x64
        if (GetRawInputData(lp, 0x10000003, buffer, ref size, header) == uint.MaxValue ||
           size < header + 8 || Marshal.ReadInt32(buffer) != 0) return 0;
        int buttons = (ushort)Marshal.ReadInt16(buffer, (int)header + 4);
        // A non-activating window can miss WPF mouse events beyond its visible
        // bounds. Use our existing raw mouse subscription until the same press ends.
        if (DraggingOverlay)
        {
            drag = false;
            previous = -10000;
            if (Desktop.GetCursorPos(out var pointer))
                OverlayPointer?.Invoke(pointer.Point, (buttons & 2) != 0);
            return 0;
        }
        if (buttons == 0 || !Desktop.GetCursorPos(out var xy)) return 0;
        Point p = xy.Point;
        var hit = Desktop.WindowFromPoint(xy);
        if (Desktop.IsMine(hit)) { drag = false; previous = -10000; return 0; }
        if ((buttons & (0x400 | 0x800 | 4 | 16 | 64 | 256)) != 0)
        {
            drag = false; previous = -10000; OutsideInput?.Invoke(); return 0;
        }
        if ((buttons & 1) != 0)
        {
            OutsideInput?.Invoke();
            window = Desktop.GetAncestor(hit, 2);
            long now = clock.ElapsedMilliseconds;
            twice = lastWindow == window && now - previous <= Desktop.GetDoubleClickTime() && (p - last).Length <= 7;
            previous = now; last = p; lastWindow = window;
            first = p; drag = window != 0;
        }
        if ((buttons & 2) != 0 && drag)
        {
            drag = false;
            if (!twice && (p - first).Length < 3) return 0;
            SelectionTrace.Mark("Gesture");
            var fg = Desktop.GetForegroundWindow();
            if (fg == 0 || Desktop.IsMine(fg) || fg != window) return 0;
            Selected?.Invoke(fg, first, p);
        }
        return 0;
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Enable(false);
        timer.Stop();
        source.RemoveHook(OnMessage);
        source.Dispose();
        Marshal.FreeHGlobal(buffer);
    }
}
