using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace QuickTranslate;

// Window bounds and folds are in physical pixels. The disposable layer that
// hosts this visual never takes ownership of the controls or the translation.
internal sealed class FoldTransition : FrameworkElement
{
    internal sealed record Snapshot(BitmapSource Bitmap, Rect Bounds, double Margin = 0);

    // Use the client content, independent of HWND opacity and native chrome.
    // A live brush keeps the landing image current while text is streaming.
    private sealed class View(Window window, FrameworkElement content)
    {
        private readonly VisualBrush brush = new(content)
        {
            ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill,
            AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top, AutoLayoutContent = false
        };
        private Rect client;
        internal Rect Bounds { get; private set; }
        internal double Margin { get; private set; }

        internal bool Update()
        {
            var previousClient = client;
            var previousSize = Bounds.Size;
            var previousMargin = Margin;
            var size = window.RenderSize;
            var origin = window.PointToScreen(new Point());
            Bounds = new Rect(origin, window.PointToScreen(new Point(size.Width, size.Height)));
            var offset = content.PointToScreen(new Point()) - origin;
            var contentSize = content.RenderSize;
            var dpi = VisualTreeHelper.GetDpi(window);
            if (window is Overlay overlay)
            {
                var card = overlay.IsMini ? overlay.MiniCard : overlay.Card;
                Margin = card.Margin.Left * dpi.DpiScaleX;
            }
            client = new Rect(offset.X, offset.Y, contentSize.Width * dpi.DpiScaleX, contentSize.Height * dpi.DpiScaleY);
            var viewbox = new Rect(contentSize);
            if (brush.Viewbox != viewbox) brush.Viewbox = viewbox;
            return client != previousClient || Bounds.Size != previousSize || Margin != previousMargin;
        }

        internal static View? From(Window window)
        {
            if (!window.IsVisible || window.Content is not FrameworkElement content ||
                PresentationSource.FromVisual(window) == null) return null;
            window.UpdateLayout();
            var view = new View(window, content);
            view.Update();
            var bounds = view.Bounds;
            return bounds.Width >= 1 && bounds.Height >= 1 && bounds.Width * bounds.Height <= 10_000_000 ? view : null;
        }

        internal void Draw(DrawingContext dc)
        {
            dc.DrawRectangle(window.Background ?? Brushes.Transparent, null, new Rect(Bounds.Size));
            dc.DrawRectangle(brush, null, client);
        }

        internal BitmapSource Render()
        {
            var drawing = new DrawingVisual();
            using (var dc = drawing.RenderOpen()) Draw(dc);
            // Bound the synchronous software copy for a maximized high-DPI
            // editor. The animation still uses physical coordinates and the
            // live destination is always painted at the monitor's full DPI.
            var scale = Math.Min(1, Math.Sqrt(2_000_000 / (Bounds.Width * Bounds.Height)));
            return Rasterize(drawing, new Rect(Bounds.Size), scale);
        }
    }

    internal static Snapshot? Capture(Window window) =>
        View.From(window) is { } view ? new Snapshot(view.Render(), view.Bounds, view.Margin) : null;

    // Render only the visible composition, never the hidden intermediate view
    // or a screenshot of the desktop. A long flight may span two monitors.
    internal Snapshot? CaptureFrame()
    {
        if (Progress <= 0 && before != null) return before;
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen()) DrawFrame(dc);
        var rect = drawing.ContentBounds;
        if (rect.IsEmpty || rect.Width < 1 || rect.Height < 1) return null;
        var bounds = new Rect(new Point(Math.Floor(rect.Left), Math.Floor(rect.Top)),
            new Point(Math.Ceiling(rect.Right), Math.Ceiling(rect.Bottom)));
        return new Snapshot(Rasterize(drawing, bounds), bounds);
    }

    private static BitmapSource Rasterize(DrawingVisual drawing, Rect bounds, double scale = 1)
    {
        drawing.Offset = new Vector(-bounds.Left, -bounds.Top);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(bounds.Width * scale), (int)Math.Ceiling(bounds.Height * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        bitmap.Freeze();
        return bitmap;
    }

    private readonly Snapshot? before;
    private View? target;
    private BitmapSource? panelImage;
    private readonly FoldSheet sheet = new();
    private DrawingGroup? texture;
    private Size textureSize;
    private bool textureOutgoing;
    private double dpi, joint;
    private Rect landing, priorLanding;
    private double lastTime, retargetedAt;
    private bool renderFailed;
    internal Action? RenderFailed { get; set; }
    internal double Progress { get; set; }
    internal Rect SourceBounds { get; }
    internal Rect TargetBounds => target!.Bounds;
    internal Rect CoverBounds { get; }
    internal Rect RequiredBounds => BoundsFor(Rect.Union(TargetBounds, landing), dpi);

    internal Rect BoundsFor(Rect destination, double scale)
    {
        var bounds = Rect.Union(SourceBounds, destination);
        // Reserve the tilt of a normal-sized card even for a single line.
        // Otherwise each wrap grows the left margin by a pixel and forces a
        // synchronous 3D snapshot and a new HWND halfway through the turn.
        bounds.Inflate(Math.Ceiling(Math.Max(12 * scale, .02 * Math.Max(SourceBounds.Height, destination.Height))),
            Math.Ceiling(20 * scale + Math.Max(12 * scale, .02 * Math.Max(SourceBounds.Width, destination.Width))));
        return bounds;
    }
    internal bool HasLanded => Progress >= 1 && landing == TargetBounds;

    internal FoldTransition(Snapshot before) : this(before.Bounds) => this.before = before;

    // A newly opened side panel starts folded at its own position. There
    // is no outgoing view and no reason to copy the main editor's contents.
    internal FoldTransition(Rect bounds)
    {
        IsHitTestVisible = false;
        Focusable = false;
        SourceBounds = bounds;
        CoverBounds = BoundsFor(bounds, Math.Max(1, Desktop.Scale(bounds.TopLeft)));
    }

    internal bool SetDestination(Window destination)
    {
        target = View.From(destination);
        if (target == null) return false;

        landing = TargetBounds;
        dpi = Math.Clamp(VisualTreeHelper.GetDpi(destination).DpiScaleX, 1, 4);
        // Make the two halves symmetric for similar views, allowing more
        // time for the taller one without a discontinuity at equal heights.
        joint = before == null ? .555 :
            .5 + .10 * (SourceBounds.Height - landing.Height) / (SourceBounds.Height + landing.Height);
        return true;
    }

    // A closing panel is removed from the window tree synchronously. Keep
    // only its rendered appearance for the reverse turn, never the editor.
    internal bool FreezePanel(DeepSeekSettings panel, FoldTransition? opening)
    {
        if (!SetDestination(panel)) return false;
        panelImage = target!.Render();
        if (opening != null)
        {
            landing = opening.landing;
            joint = opening.joint;
        }
        return true;
    }

    internal void Advance(double time)
    {
        var previous = TargetBounds;
        if (target!.Update() && !textureOutgoing) texture = null;
        // A streaming line can move an anchored mini card to the opposite
        // side of the paragraph. Allow up to a quarter of a cycle to settle
        // even for a last-frame change, but never wait for the stream to finish.
        if (TargetBounds != previous)
        {
            priorLanding = landing;
            retargetedAt = lastTime;
        }
        if (landing != TargetBounds)
        {
            var t = time >= 1.25 ? 1 : Smooth(retargetedAt, Math.Min(1.25, retargetedAt + .25), time);
            landing = t == 1 ? TargetBounds : new Rect(
                Mix(priorLanding.Left, TargetBounds.Left, t), Mix(priorLanding.Top, TargetBounds.Top, t),
                Mix(priorLanding.Width, TargetBounds.Width, t), Mix(priorLanding.Height, TargetBounds.Height, t));
        }
        lastTime = time;
        Progress = Math.Min(1, time);
    }

    private static double Mix(double a, double b, double t) => a + (b - a) * t;
    private static double Smooth(double a, double b, double t)
    {
        var value = Math.Clamp((t - a) / (b - a), 0, 1);
        return value * value * (3 - 2 * value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (renderFailed || PresentationSource.FromVisual(this)?.CompositionTarget is not { } composition) return;
        try
        {
            var transform = composition.TransformFromDevice;
            var origin = transform.Transform(PointToScreen(new Point()));
            transform.Translate(-origin.X, -origin.Y);
            dc.PushTransform(new MatrixTransform(transform));
            try { DrawFrame(dc); }
            finally { dc.Pop(); }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            renderFailed = true;
            Debug.WriteLine($"BIN fold rendering failed: {error.Message}");
            // Closing an HWND inside OnRender would invalidate WPF's active render pass.
            Dispatcher.InvokeAsync(() => RenderFailed?.Invoke(), DispatcherPriority.Normal);
        }
    }

    // Smooth acceleration, with zero velocity and acceleration at either end.
    private static double Ease(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * t * (10 + t * (-15 + 6 * t));
    }

    private void DrawFrame(DrawingContext dc)
    {
        if (target == null || (Progress <= 0 && before != null))
        {
            if (before != null) dc.DrawImage(before.Bitmap, SourceBounds);
            return;
        }

        var b = landing;
        if (Progress >= 1)
        {
            // Bypass all texture filtering at the handoff. The live view can
            // still change while the final line of a translation is wrapping.
            DrawTarget(dc, b.TopLeft);
            return;
        }

        // Reuse the incoming half of the same four-face fold for settings.
        var p = before == null ? Mix(joint, 1, Progress) : Progress;
        var a = before == null ? b : SourceBounds;
        var start = new Point(a.X + a.Width / 2, a.Y + a.Height / 2);
        var end = new Point(b.X + b.Width / 2, b.Y + b.Height / 2);
        var center = start + (end - start) * Smooth(0, 1, p);
        var wave = Math.Sin(p * Math.PI);
        center.Y -= 16 * dpi * wave * wave;

        // While the folds touch, both views have the same strip width, height,
        // perspective and solid paper colour. Only then swap the texture.
        bool outgoing = before != null && p < joint;
        double k = outgoing ? p / joint : (1 - p) / (1 - joint);
        var view = outgoing ? a : b;
        double sourceMargin = before?.Margin ?? 0;
        double margin = outgoing ? sourceMargin : target.Margin;
        margin = Math.Clamp(margin, 0, .45 * Math.Min(view.Width, view.Height));
        double width = view.Width - 2 * margin, height = view.Height - 2 * margin;
        double stripWidth = .89 * Math.Min(a.Width - 2 * sourceMargin, b.Width - 2 * target.Margin);
        double stripHeight = Math.Min(10 * dpi, .19 * Math.Min(a.Height - 2 * sourceMargin, b.Height - 2 * target.Margin));
        // Ease the projected dimensions directly. Easing the angle first and
        // then taking its cosine held the height still before a sudden collapse.
        double fold = Smooth(0, 1, k);
        double w = Mix(width, Math.Max(1, stripWidth), fold);
        double h = Math.Max(1, Mix(height, stripHeight, fold));
        double bend = Math.Sin(fold * Math.PI / 2);
        double depth = Mix(.25 * height * bend, 65 * dpi, Smooth(.60, 1, k));

        // A retained VisualBrush continues to show streamed text. Only rebuild
        // the drawing when switching faces or when its client geometry changes.
        if (texture == null || textureOutgoing != outgoing || textureSize != view.Size)
        {
            texture = new DrawingGroup();
            textureOutgoing = outgoing;
            textureSize = view.Size;
            using var ink = texture.Open();
            if (outgoing) ink.DrawImage(before!.Bitmap, new Rect(a.Size));
            else DrawTarget(ink, default);
        }
        double tilt = -.028 * wave * wave;
        var (sin, cos) = Math.SinCos(tilt);
        dc.PushTransform(new MatrixTransform(cos, sin, -sin, cos, center.X, center.Y));
        sheet.Draw(dc, texture, view.Size, margin, w, h, depth / (880 * dpi),
            bend, Ease((k - .72) / .268), dpi);
        dc.Pop();
    }

    private void DrawTarget(DrawingContext dc, Point origin)
    {
        if (panelImage != null)
        {
            dc.DrawImage(panelImage, new Rect(origin, landing.Size));
            return;
        }
        dc.PushTransform(new MatrixTransform(landing.Width / TargetBounds.Width, 0, 0,
            landing.Height / TargetBounds.Height, origin.X, origin.Y));
        target!.Draw(dc);
        dc.Pop();
    }
}
