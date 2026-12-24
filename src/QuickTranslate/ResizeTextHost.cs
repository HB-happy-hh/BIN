using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace QuickTranslate;

// Native resizing can produce several layouts between paints. Keep the last
// painted line breaks until WPF is ready to draw the newest exact width.
public sealed class ResizeTextHost : Decorator
{
    private double? frameWidth;
    private DispatcherOperation? pending;

    internal void SetResizing(bool active)
    {
        if (active == frameWidth.HasValue) return;
        frameWidth = active ? ActualWidth : null;
        // The previous text layout can briefly be wider than a shrinking viewport.
        ClipToBounds = active;
        if (active) return;
        pending?.Abort();
        pending = null;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if (frameWidth is not { } width) return base.MeasureOverride(constraint);
        var desired = base.MeasureOverride(new Size(width, constraint.Height));
        // A wider previous line must not prevent the host from shrinking.
        return new Size(Math.Min(constraint.Width, desired.Width), desired.Height);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        if (frameWidth is not { } width) return base.ArrangeOverride(arrangeSize);
        // A native WM_SIZE can force a synchronous CompositionTarget.Rendering.
        // Post once so that a burst of nested resizes cannot reflow every time.
        if (pending == null && width != arrangeSize.Width)
            pending = Dispatcher.InvokeAsync(ApplyWidth, DispatcherPriority.Render);
        base.ArrangeOverride(new Size(width, arrangeSize.Height));
        return arrangeSize;
    }

    private void ApplyWidth()
    {
        pending = null;
        if (frameWidth == null || frameWidth == ActualWidth) return;
        frameWidth = ActualWidth;
        InvalidateMeasure();
    }
}
