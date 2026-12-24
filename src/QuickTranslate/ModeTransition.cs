using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace QuickTranslate;

// Only the old view is frozen. The request and its text move synchronously, even
// when animation is disabled, preparation fails or another switch interrupts us.
internal sealed class ModeTransition
{
    private static ModeTransition? active;
    internal static bool IsRunning => active != null;
    internal static bool IsClosingSettings => active?.closingOwner != null;
    internal static bool IsOpeningHome => active is { destination: Home, revealed: false };

    private readonly Window destination, layer;
    private readonly FoldTransition scene;
    private readonly Rect coverBounds;
    private readonly DispatcherTimer watchdog;
    private readonly int duration;
    private Action? restoreOpacity;
    private nint cloakedTarget;
    private Window? stationaryCover;
    private nint movingLayer;
    private bool layoutSubmitted, handoffSubmitted;
    private Rect area;
    private nint? foreground;
    private bool finished, revealed, inFrame, finishQueued;
    private TimeSpan? lastRender;
    private Window? closingOwner;
    private double startProgress, elapsedMs;

    internal static void OpenSettings(DeepSeekSettings dialog, bool animate = true)
    {
        dialog.FoldOnClose = true;
        if (!IsClosingSettings || active?.closingOwner != dialog.Owner || !animate) Cancel();
        var transition = animate ? PrepareSettings(dialog, closing: false) : null;
        bool playing = false;
        try
        {
            dialog.Show();
            if (transition != null && active == transition) playing = transition.Play();
        }
        finally { if (!playing) transition?.Finish(); }
    }

    internal static void FoldSettings(DeepSeekSettings dialog)
    {
        // With no frame on screen yet, a second gear press should simply
        // retire the opening layer when the native panel closes.
        if (active != null && (active.destination != dialog || active.scene.Progress <= 0)) return;
        var transition = PrepareSettings(dialog, closing: true);
        if (transition != null && !transition.Play()) transition.Finish();
    }

    private static ModeTransition? PrepareSettings(DeepSeekSettings dialog, bool closing)
    {
        var previous = active;
        ModeTransition? transition = null;
        try
        {
            // EnsureHandle and bitmap rendering can pump a composition pass.
            // Stop the current clock before either can change the visible fold.
            previous?.StopPlayback();
            if (!SystemParameters.ClientAreaAnimation ||
                dialog.Owner is not { IsVisible: true, WindowState: not WindowState.Minimized }) return null;
            // SourceInitialized docks the panel on the available side.
            // Cloak it before Show can submit a full, unfolded frame.
            var hwnd = new WindowInteropHelper(dialog).EnsureHandle();
            if (!Desktop.GetWindowRect(hwnd, out var r) || r.Right <= r.Left || r.Bottom <= r.Top) return null;
            var bounds = new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
            var scene = new FoldTransition(bounds) { Progress = previous?.scene.Progress ?? (closing ? 1 : 0) };
            if (closing && !scene.FreezePanel(dialog, previous?.scene)) return null;

            transition = new ModeTransition(scene, dialog, 320, previous);
            if (closing) transition.closingOwner = dialog.Owner;
            if (closing && !transition.CoverSource()) return null;
            if (transition.Conceal())
            {
                dialog.Closed += transition.PanelClosed;
                return active = transition;
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Debug.WriteLine($"BIN settings fold skipped: {error.Message}");
        }
        finally
        {
            previous?.Finish(closeLayer: transition == null);
            if (transition != null && active != transition) transition.Finish();
        }
        return null;
    }

    private void PanelClosed(object? sender, EventArgs e)
    {
        // The OS has destroyed the panel. A detached fold can finish from
        // its snapshot, but an interrupted opening must retire immediately.
        cloakedTarget = 0;
        if (closingOwner == null) Finish();
    }

    internal static void Switch(Window source, Window destination, Action changeView)
    {
        // On a second click the user is looking at the folded sheet. Keep
        // it in place and leave the intermediate HWND hidden until it moves.
        var previous = active;
        if (previous != null && (previous.destination != source || !previous.watchdog.IsEnabled || previous.revealed))
        {
            Cancel();
            previous = null;
        }
        var transition = Prepare(source, destination, previous);
        bool playing = false;
        nint oldWindow = 0;
        try
        {
            // Overlay.Reset changes its size before Hide. Prevent DWM from
            // presenting those changes or fading out the old Home frame.
            if (transition != null && previous == null && source != destination)
            {
                var hwnd = new WindowInteropHelper(source).Handle;
                if (Cloak(hwnd, true)) oldWindow = hwnd;
            }
            changeView();
            if (transition != null && active == transition)
                playing = transition.Play();
        }
        finally
        {
            if (oldWindow != 0) Cloak(oldWindow, false);
            previous?.Finish(closeLayer: false);
            // Never swallow an exception from, or retry, the actual state transfer.
            if (!playing) transition?.Finish();
        }
    }

    private static ModeTransition? Prepare(Window source, Window destination, ModeTransition? previous)
    {
        ModeTransition? transition = null;
        try
        {
            if (SystemParameters.ClientAreaAnimation && source.IsVisible && source.WindowState != WindowState.Minimized)
            {
                previous?.StopPlayback();
                var before = previous == null ? FoldTransition.Capture(source) : previous.scene.CaptureFrame();
                if (before != null)
                {
                    int duration = previous != null ? 300 : source == destination ? 420 : 480;
                    transition = new ModeTransition(new FoldTransition(before), destination, duration, previous);
                    // SizeToContent can render inside Show(). Cover before changing the layout.
                    if (transition.CoverSource() && transition.Conceal())
                        return active = transition;
                }
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Debug.WriteLine($"BIN transition preparation skipped: {error.Message}");
        }
        previous?.Finish(closeLayer: transition == null);
        transition?.Finish();
        return null;
    }

    internal static void CancelFor(Window window)
    {
        if (active?.destination == window) Cancel();
    }

    internal static void Cancel()
    {
        if (active is not { } transition) return;
        // Outside input or a superseding request must not pull Home back over
        // the user's new window when the interrupted fold is cleaned up.
        transition.foreground = null;
        transition.Finish();
    }

    private ModeTransition(FoldTransition scene, Window destination, int duration, ModeTransition? previous = null)
    {
        this.destination = destination;
        this.duration = duration;
        this.scene = scene;
        scene.RenderFailed = Finish;
        coverBounds = previous == null ? InitialCoverBounds() : scene.CoverBounds;
        layer = previous?.layer ?? CreateLayer(coverBounds);
        if (previous != null)
        {
            area = previous.area;
            if (previous.destination == destination)
            {
                restoreOpacity = previous.restoreOpacity;
                previous.restoreOpacity = null;
                cloakedTarget = previous.cloakedTarget;
                previous.cloakedTarget = 0;
            }
        }
        layer.Closed += LayerClosed;
        // A reopening panel has no live visual until Show. Keep the old
        // sheet in place through that first layout instead of painting blank.
        if (previous?.closingOwner == null) layer.Content = scene;
        watchdog = new DispatcherTimer(DispatcherPriority.Normal, layer.Dispatcher)
        { Interval = TimeSpan.FromMilliseconds(duration + 300) };
        watchdog.Tick += (_, _) => Finish();
    }

    private static Window CreateLayer(Rect bounds)
    {
        var scale = Math.Max(1, Desktop.Scale(bounds.TopLeft));
        var layer = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Topmost = true,
            Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.Manual,
            ShowInTaskbar = false,
            ShowActivated = false,
            Focusable = false,
            IsHitTestVisible = false,
            Left = bounds.Left / scale, Top = bounds.Top / scale,
            Width = bounds.Width / scale, Height = bounds.Height / scale
        };
        layer.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(layer).Handle;
            // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT
            Desktop.SetStyle(hwnd, -20, Desktop.GetStyle(hwnd, -20) | (nint)0x080000A0);
            HwndSource.FromHwnd(hwnd)?.AddHook(HitTest);
        };
        return layer;
    }

    private void LayerClosed(object? sender, EventArgs e) => Finish(closeLayer: false);

    private static nint HitTest(nint hwnd, int msg, nint wp, nint lp, ref bool handled)
    {
        if (msg == 0x0084) { handled = true; return -1; } // HTTRANSPARENT
        if (msg == 0x0021) { handled = true; return 3; }  // MA_NOACTIVATE
        return 0;
    }

    private bool ShowLayer(Rect bounds)
    {
        if (layer.IsVisible) return true;
        // Correct monitor/DPI rounding before the first bitmap is visible.
        new WindowInteropHelper(layer).EnsureHandle();
        if (!Position(bounds)) return false;
        layer.Show();
        return !finished;
    }

    private Rect InitialCoverBounds()
    {
        // A hidden editor retains its HWND. Include its last rectangle before
        // showing the cover so expanding up/left need not move a visible layer.
        // Play still measures the actual destination after the state transfer.
        if (destination is not Home { WindowState: WindowState.Normal }) return scene.CoverBounds;
        var hwnd = new WindowInteropHelper(destination).Handle;
        if (hwnd == 0 || !Desktop.GetWindowRect(hwnd, out var r) || r.Right <= r.Left || r.Bottom <= r.Top)
            return scene.CoverBounds;
        var editor = new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        var expanded = scene.BoundsFor(editor, Desktop.Scale(editor.TopLeft));
        return FitsLayer(expanded) ? expanded : scene.CoverBounds;
    }

    private bool CoverSource()
    {
        if (!ShowLayer(coverBounds)) return false;
        layer.UpdateLayout();
        return !finished && Position(scene.SourceBounds);
    }

    // SetWindowPos can present a layered window's previous bitmap at its new
    // origin for one refresh, even with SWP_NOCOPYBITS. Hold the current image
    // at its original screen coordinates while the compositor replaces it.
    private bool HoldForMove(nint hwnd)
    {
        if (stationaryCover != null) return true;
        var shot = scene.CaptureFrame();
        if (shot == null) return false;
        stationaryCover = CreateLayer(shot.Bounds);
        stationaryCover.Content = new System.Windows.Controls.Image
        {
            Source = shot.Bitmap, Stretch = Stretch.Fill
        };
        stationaryCover.Show();
        if (!Cloak(hwnd, true)) return false;
        movingLayer = hwnd;
        layoutSubmitted = false;
        return true;
    }

    private void ReleaseCover()
    {
        // WM_CLOSE can synchronously generate DPI/resize messages and re-enter
        // rendering. Relinquish ownership before calling into either HWND.
        var cover = stationaryCover;
        stationaryCover = null;
        var hwnd = movingLayer;
        movingLayer = 0;
        if (hwnd != 0) Cloak(hwnd, false);
        if (cover != null) CloseTransient(cover);
    }

    private void CloseTransient(Window window)
    {
        void Close()
        {
            try { window.Close(); }
            catch (InvalidOperationException ex)
            {
                // WPF may already be closing the HWND during application shutdown.
                Debug.WriteLine($"BIN transition window already closing: {ex.Message}");
            }
        }

        // Destroying the hidden owner of a no-taskbar window can trigger a
        // nested composition pass. Only close after the current render returns.
        if (inFrame) window.Dispatcher.InvokeAsync(Close, DispatcherPriority.Normal);
        else Close();
    }

    private static bool FitsLayer(Rect bounds) =>
        bounds.Width * bounds.Height <= 10_000_000 && bounds.Width <= 6500 && bounds.Height <= 6500;

    // Screen coordinates are physical pixels, including on negative-origin monitors.
    private bool Position(Rect bounds)
    {
        if (area.Contains(bounds)) return true;
        var desktop = System.Windows.Forms.SystemInformation.VirtualScreen;
        bounds.Intersect(new Rect(desktop.Left, desktop.Top, desktop.Width, desktop.Height));
        if (!bounds.IsEmpty && area.Contains(bounds)) return true;
        if (bounds.IsEmpty || bounds.Width < 1 || bounds.Height < 1) return false;
        // Keep existing margins on every side. Wrapping text may need a larger
        // surface, but reducing one edge never warrants moving the origin.
        if (area.Width > 0) bounds.Union(area);
        if (!FitsLayer(bounds)) return false;
        int left = (int)Math.Floor(bounds.Left), top = (int)Math.Floor(bounds.Top);
        int width = (int)Math.Ceiling(bounds.Right) - left, height = (int)Math.Ceiling(bounds.Bottom) - top;
        var hwnd = new WindowInteropHelper(layer).Handle;
        bool Move() => Desktop.SetWindowPos(hwnd, -1, left, top, width, height, 0x0310);
        bool InPlace() => Desktop.GetWindowRect(hwnd, out var rect) &&
            rect.Left == left && rect.Top == top && rect.Right == left + width && rect.Bottom == top + height;
        // Avoid a redundant software copy when the handle is already in place.
        if (area.Width == 0 && InPlace())
        {
            area = new Rect(left, top, width, height);
            return true;
        }
        if (area.Width > 0 && (left != area.Left || top != area.Top) && !HoldForMove(hwnd))
            return false;
        if (!Move()) return false;
        // WPF can apply a suggested size synchronously during WM_DPICHANGED.
        if (!InPlace() && (!Move() || !InPlace())) return false;
        area = new Rect(left, top, width, height);
        scene.InvalidateVisual();
        layer.UpdateLayout();
        return true;
    }

    private bool Conceal()
    {
        if (cloakedTarget != 0) return true;
        // WPF opacity changes are asynchronous. A layered HWND can otherwise
        // move its last submitted pixels to the new location during SetMini.
        var hwnd = new WindowInteropHelper(destination).EnsureHandle();
        if (hwnd == 0 || !Cloak(hwnd, true)) return false;
        cloakedTarget = hwnd;
        if (destination.AllowsTransparency)
        {
            var opacity = destination.Opacity;
            var window = destination;
            restoreOpacity = () => window.SetCurrentValue(UIElement.OpacityProperty, opacity);
            destination.SetCurrentValue(UIElement.OpacityProperty, 0d);
        }
        return true;
    }

    private bool Play()
    {
        try
        {
            foreground = Desktop.GetForegroundWindow();
            if (!destination.IsVisible || destination.WindowState == WindowState.Minimized ||
                (closingOwner == null && !scene.SetDestination(destination)) || finished) return false;
            if (layer.Content != scene) layer.Content = scene;
            // An opening panel has no earlier source layer.
            if (!ShowLayer(scene.RequiredBounds) || !Position(scene.RequiredBounds) || finished) return false;
            startProgress = scene.Progress;
            CompositionTarget.Rendering += Frame;
            watchdog.Start();
            return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Debug.WriteLine($"BIN fold playback skipped: {error.Message}");
            return false;
        }
    }

    private void Frame(object? sender, EventArgs args)
    {
        if (finished || finishQueued || inFrame || !watchdog.IsEnabled ||
            args is not RenderingEventArgs e || lastRender == e.RenderingTime) return;
        // Use presentation timestamps rather than the (jittery) time at which
        // the dispatcher happened to run. Never catch up a whole layout stall
        // in one frame. The independent watchdog still bounds a stalled UI.
        double deltaMs = (e.RenderingTime - (lastRender ?? e.RenderingTime)).TotalMilliseconds;
        lastRender = e.RenderingTime;
        inFrame = true;
        try
        {
            var liveWindow = closingOwner ?? destination;
            if (!liveWindow.IsVisible || liveWindow.WindowState == WindowState.Minimized ||
                liveWindow.Owner?.WindowState == WindowState.Minimized)
            {
                Finish();
                return;
            }
            if (revealed)
            {
                // A WPF tick can precede the actual desktop refresh. Keep the
                // last picture until the live window has had a full pass.
                if (handoffSubmitted) Finish();
                else handoffSubmitted = true;
                return;
            }
            if (stationaryCover != null)
            {
                // Rendering runs before WPF submits the frame. Do not reveal a
                // moved HWND in the callback that paints its first new pixels.
                if (!layoutSubmitted)
                {
                    scene.InvalidateVisual();
                    layoutSubmitted = true;
                    return;
                }
                if (movingLayer != 0)
                {
                    Cloak(movingLayer, false);
                    movingLayer = 0;
                    return;
                }
                ReleaseCover();
                // The stationary image has not moved during these passes.
                deltaMs = 0;
            }
            elapsedMs += Math.Clamp(deltaMs, 0, 1000d / 30);
            double elapsed = elapsedMs / duration;
            if (closingOwner != null)
            {
                // Submit the last crease before removing the transparent layer.
                if (scene.Progress <= 0) { Finish(); return; }
                scene.Progress = Math.Max(0, startProgress - elapsed);
                scene.InvalidateVisual();
                return;
            }
            scene.Advance(startProgress + elapsed);
            if (scene.TargetBounds.Width < 1 || scene.TargetBounds.Height < 1 ||
                !Position(scene.RequiredBounds))
            {
                Finish();
                return;
            }
            scene.InvalidateVisual();
            // Commit the live pixels while still cloaked. Only expose the HWND
            // on the following composition pass, then retire the cover last.
            if (scene.HasLanded)
            {
                if (restoreOpacity != null) RestoreOpacity();
                else Reveal(completed: true);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Debug.WriteLine($"BIN fold frame skipped: {error.Message}");
            Finish();
        }
        finally { inFrame = false; }
    }

    private void RestoreOpacity()
    {
        var restore = restoreOpacity;
        restoreOpacity = null;
        restore?.Invoke();
    }

    private void Reveal(bool completed)
    {
        if (revealed) return;
        revealed = true;
        try { RestoreOpacity(); }
        finally
        {
            if (cloakedTarget != 0) Cloak(cloakedTarget, false);
            cloakedTarget = 0;
        }
        if (!destination.IsVisible || destination.WindowState == WindowState.Minimized) return;
        if (destination is Home editor) editor.ResumeSettings();
        if (foreground != Desktop.GetForegroundWindow()) return;
        // A stalled render can reach this point from the watchdog instead
        // of the last frame. Both paths must hand off to the real editor.
        if (destination is Home home)
            home.PresentEditor(home.ShowActivated);
        else if (completed && !destination.AllowsTransparency && destination.ShowActivated)
            destination.Activate();
    }

    private void Finish()
    {
        if (!inFrame)
        {
            Finish(closeLayer: true);
            return;
        }
        // Keep IsRunning true until the layer is actually retired. A second
        // switch or a release handoff must not overtake pending cleanup.
        if (finishQueued || finished) return;
        finishQueued = true;
        layer.Dispatcher.InvokeAsync(() => Finish(closeLayer: true), DispatcherPriority.Normal);
    }

    private void StopPlayback()
    {
        CompositionTarget.Rendering -= Frame;
        watchdog.Stop();
        destination.Closed -= PanelClosed;
        layer.Closed -= LayerClosed;
        scene.RenderFailed = null;
        ReleaseCover();
    }

    private void Finish(bool closeLayer)
    {
        if (finished) return;
        finished = true;
        if (active == this) active = null;
        try { StopPlayback(); }
        finally
        {
            // Even if the temporary cover fails to close, the user's actual
            // window must never be left transparent or cloaked.
            try { Reveal(completed: false); }
            finally { if (closeLayer) CloseTransient(layer); }
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    private static bool Cloak(nint hwnd, bool value)
    {
        int enabled = value ? 1 : 0;
        try { return DwmSetWindowAttribute(hwnd, 13 /* DWMWA_CLOAK */, ref enabled, sizeof(int)) == 0; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }
}
