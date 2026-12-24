using QuickTranslate;
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

internal static partial class Program
{
    static void CheckWidthFit()
    {
        const string text = "请求错误：智能体有多少次请求失败？这可能包括 API 错误或工具调用失败。为了让您的智能体在生产环境中更稳健地应对这些错误，您可以随后设置回退或重试。例如，如果 LLM 提供商 A 宕机，您可以切换到 LLM 提供商 B 作为备份。";
        foreach (bool mini in new[] { true, false })
        {
            var area = SystemParameters.WorkArea;
            var view = new Overlay { Opacity = 0, ShowActivated = false, IsHitTestVisible = false,
                Left = area.Left + 8, Top = area.Top + 8 };
            var surface = mini ? view.MiniCard : view.Card;
            var grips = mini ? view.MiniResizeFrame : view.ResizeFrame;
            var editor = mini ? view.MiniOutput : view.Output;
            var footer = mini ? (FrameworkElement)view.MiniActions : view.Actions;
            var right = (FrameworkElement)grips.Children[4];
            var left = (FrameworkElement)grips.Children[3];
            void Drag(FrameworkElement grip, double x, double y, bool release)
            {
                var start = grip.PointToScreen(default);
                double scale = VisualTreeHelper.GetDpi(view).DpiScaleX;
                view.BeginDrag(start, grip);
                view.MoveDrag(start + new Vector(x * scale, y * scale));
                if (release) view.EndDrag();
                NextResizeFrame(view);
            }
            void WaitForFit() => Until(() => { }, () => view.SizeToContent == SizeToContent.WidthAndHeight && double.IsNaN(surface.Height));
            try
            {
                view.Chip.Visibility = Visibility.Collapsed;
                view.Card.Visibility = Visibility.Visible;
                view.Original.Text = "Original text for the split view.";
                view.Append(text);
                view.Finish(new TranslationPlan());
                if (mini) Click(view.MiniButton);
                view.Show();
                NextResizeFrame(view);
                double wide = Math.Min(765, area.Width - 60);
                double narrow = 360;
                Drag(right, narrow - surface.ActualWidth, 0, true);
                WaitForFit();
                var scroll = mini ? (ScrollViewer)editor.Template.FindName("PART_ContentHost", editor) : view.Body;
                double line = TextBlock.GetLineHeight(editor);
                double height = surface.ActualHeight;
                double actionY = footer.TranslatePoint(default, surface).Y;
                var origin = surface.PointToScreen(default);
                Check(scroll.ScrollableHeight > 0 && Math.Abs(scroll.ViewportHeight - 5 * line) < 1,
                    $"{surface.Name} narrow preview {scroll.ViewportHeight} must show five lines");
                editor.Select(5, 3);
                var selected = editor.SelectedText;
                bool intermediate = false;
                void RecordStep(object sender, SizeChangedEventArgs e) =>
                    intermediate |= e.NewSize.Height < height - 1 && e.NewSize.Height > height - 2 * line + 1;
                surface.SizeChanged += RecordStep;
                Drag(right, wide - surface.ActualWidth, 0, false);
                Until(() => { }, () => double.IsNaN(surface.Height) && surface.ActualHeight < height - line + 1);
                surface.SizeChanged -= RecordStep;
                Check((intermediate || !SystemParameters.ClientAreaAnimation) && view.IsDragging,
                    $"{surface.Name} must animate before releasing the pointer");
                view.EndDrag();
                NextResizeFrame(view);
                var wideSize = surface.RenderSize;
                Check((surface.PointToScreen(default) - origin).Length < 2 &&
                    Math.Abs(height - wideSize.Height - 2 * line) <= 1 && scroll.ScrollableHeight < 1 &&
                    Math.Abs(actionY - footer.TranslatePoint(default, surface).Y - 2 * line) <= 1 &&
                    editor.SelectedText == selected && !view.IsActive,
                    $"{surface.Name} widen: {height} -> {wideSize}, text viewport {scroll.ViewportHeight}, extent {scroll.ExtentHeight}");
                var pinned = surface.PointToScreen(new Point(wideSize.Width, 0));
                Drag(left, wideSize.Width - narrow, 0, true);
                WaitForFit();
                Check(Math.Abs(surface.ActualHeight - height) <= 1 && scroll.ScrollableHeight > 0 &&
                    (surface.PointToScreen(new Point(surface.ActualWidth, 0)) - pinned).Length < 2,
                    $"{surface.Name} quick left release must grow downward, preserving the right edge");
                Drag(left, narrow - wideSize.Width, 0, true);
                WaitForFit();
                Check(Math.Abs(surface.ActualHeight - wideSize.Height) <= 1 &&
                    Math.Abs(surface.ActualWidth - wideSize.Width) <= 1, "release before first render must finish fitting");
                var state = view.CaptureReload();
                _ = System.Text.Json.JsonSerializer.Serialize(state);
                Check(mini ? state.MiniWidth != null && state.MiniHeight == null : state.Height == null,
                    "handoff must remember width but never an intermediate height");
                Click(mini ? view.ExpandButton : view.MiniButton);
                Click(mini ? view.MiniButton : view.ExpandButton);
                NextResizeFrame(view);
                Check(Math.Abs(surface.ActualHeight - wideSize.Height) <= 1 && Math.Abs(surface.ActualWidth - wideSize.Width) <= 1,
                    "switching mode lost auto height");
                if (!mini)
                {
                    Click(view.OriginalButton);
                    NextResizeFrame(view);
                    double splitHeight = surface.ActualHeight;
                    Drag(right, narrow - surface.ActualWidth, 0, true);
                    WaitForFit();
                    Check(view.OriginalBox.IsVisible && view.ReadingDivider.IsVisible &&
                        Math.Abs(view.Body.ViewportHeight - 5 * line) < 1 &&
                        Math.Abs(view.OriginalBox.ActualHeight - 5 * TextBlock.GetLineHeight(view.Original)) < 1,
                        "side drag with original open should keep the paired reading rows");
                    Drag(right, wideSize.Width - surface.ActualWidth, 0, true);
                    WaitForFit();
                    Check(Math.Abs(surface.ActualHeight - splitHeight) < 1, "split view must contract with the text");
                    Click(view.OriginalButton);
                    NextResizeFrame(view);
                }
                Drag(right, narrow - surface.ActualWidth, 0, true);
                Drag(right, wideSize.Width - narrow, 0, true);
                WaitForFit();
                Check(Math.Abs(surface.ActualWidth - wideSize.Width) < 1 &&
                    Math.Abs(surface.ActualHeight - wideSize.Height) < 1, "second grab must not inherit the spare surface");
                Drag((FrameworkElement)grips.Children[6], 0, 52, true);
                Check(Math.Abs(surface.ActualHeight - wideSize.Height - 52) < 1.5,
                    $"{surface.Name} manual vertical drag must remain independent");
                Drag(right, -20, 0, true);
                WaitForFit();
                Check(surface.ActualHeight <= wideSize.Height + line + 1, "a side grip should reclaim manual blank space");
                var scale = VisualTreeHelper.GetDpi(view).DpiScaleY;
                var start = view.PointToScreen(default);
                view.BeginDrag(start);
                view.MoveDrag(new Point(start.X, (area.Bottom - view.ActualHeight - 6) * scale));
                view.EndDrag();
                NextResizeFrame(view);
                var top = surface.PointToScreen(default).Y;
                Drag(right, narrow - surface.ActualWidth, 0, true);
                WaitForFit();
                Check(Math.Abs(surface.PointToScreen(default).Y - top) <= 2 && scroll.ScrollableHeight > 0 &&
                    surface.PointToScreen(new Point(0, surface.ActualHeight)).Y < area.Bottom * scale + 1,
                    "narrowing near the bottom must not push the top edge up");
                view.BeginDrag(view.PointToScreen(default));
                view.MoveDrag(start);
                view.EndDrag();
                NextResizeFrame(view);
                Drag(right, wide - surface.ActualWidth, 0, true);
                view.Reset();
                NextResizeFrame(view);
                Check(!view.IsVisible && !view.IsDragging && view.SizeToContent == SizeToContent.WidthAndHeight &&
                    double.IsNaN(view.Card.Height) && double.IsNaN(view.MiniCard.Height), "reset must cancel height animation");
            }
            finally { view.Close(); }
        }
    }

    static void NextResizeFrame(Window popup)
    {
        var frame = new DispatcherFrame();
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timeout.Tick += (_, _) => frame.Continue = false;
        void AfterFrame(object? sender, EventArgs e) => frame.Continue = false;
        CompositionTarget.Rendering += AfterFrame;
        timeout.Start();
        try { Dispatcher.PushFrame(frame); }
        finally
        {
            timeout.Stop();
            CompositionTarget.Rendering -= AfterFrame;
        }
        popup.UpdateLayout();
    }

    // Count real native moves/sizes instead of imposing a frame-rate threshold on CI.
    // No mouse capture, foreground changes, network calls or visible test windows.
    static void CheckContinuousResize()
    {
        static Rect Bounds(FrameworkElement e) =>
            new(e.PointToScreen(new Point()), e.PointToScreen(new Point(e.ActualWidth, e.ActualHeight)));
        var area = SystemParameters.WorkArea;
        var popup = new Overlay { Opacity = 0, IsHitTestVisible = false, ShowActivated = false,
            Left = area.Left + (area.Width - 516) / 2, Top = area.Top + (area.Height - 336) / 2 };
        popup.Card.Visibility = Visibility.Visible;
        popup.Chip.Visibility = Visibility.Collapsed;
        popup.ApplyCardSize(480, 300, 1200, 900);
        popup.Append(string.Concat(Enumerable.Repeat("拉伸时译文要实时换行，并始终贴着窗口边缘显示。", 90)));
        popup.Finish(new TranslationPlan());
        popup.Show();
        try
        {
            NextResizeFrame(popup);
            int sizes = 0, moves = 0;
            nint Hook(nint h, int msg, nint w, nint l, ref bool handled)
            {
                if (msg == 0x05) sizes++; // WM_SIZE
                if (msg == 0x03) moves++; // WM_MOVE
                return 0;
            }
            ((HwndSource)PresentationSource.FromVisual(popup)).AddHook(Hook);
            void ExerciseGrips(Grid grips, Border surface, ScrollViewer viewport)
            {
                Check(grips.IsVisible && grips.Children.Count == 8 && viewport.ScrollableHeight > 0,
                    $"{surface.Name} should start with eight grips and scrollable text");
                foreach (FrameworkElement handle in grips.Children)
                {
                    int x = Grid.GetColumn(handle) - 1, y = Grid.GetRow(handle) - 1;
                    var pointer = Bounds(handle).TopLeft;
                    var start = Bounds(popup);
                    var initial = Bounds(surface);
                    double extent = viewport.ExtentHeight, height = Bounds(viewport).Height;
                    sizes = moves = 0;
                    popup.BeginDrag(pointer, handle);
                    foreach (int d in new[] { 4, 12, 28, 56, 72, 40, 8, -8, -32, -56, -28, 0 })
                    {
                        popup.MoveDrag(pointer + new Vector(x * d, y * d));
                        NextResizeFrame(popup);
                        var card = Bounds(surface);
                        Check(Math.Abs(card.Left - initial.Left + (x < 0 ? d : 0)) <= 2 &&
                            Math.Abs(card.Top - initial.Top + (y < 0 ? d : 0)) <= 2 &&
                            Math.Abs(card.Right - initial.Right - (x > 0 ? d : 0)) <= 2 &&
                            Math.Abs(card.Bottom - initial.Bottom - (y > 0 ? d : 0)) <= 2,
                            $"{surface.Name} resize {x},{y} by {d}, card {initial} to {card}, window {Bounds(popup)}");
                        if (d == 72 && x != 0)
                            Check(viewport.ExtentHeight < extent, $"{surface.Name} must reflow long text during widening");
                        if (y != 0)
                            Check(Math.Abs(Bounds(viewport).Height - height - d) <= 2,
                                $"{surface.Name} visible text area should follow the edge by {d}px");
                    }
                    popup.EndDrag();
                    popup.UpdateLayout();
                    Check(sizes <= 2 && moves <= 2, $"{surface.Name} resize {x},{y} made {sizes} native resizes and {moves} moves");
                    Check(Bounds(popup) == start && Bounds(surface) == initial && !popup.IsActive &&
                        popup.SizeToContent == SizeToContent.WidthAndHeight && surface.Effect != null,
                        $"{surface.Name} resize {x},{y} did not release the spare surface");
                }
            }

            ExerciseGrips(popup.ResizeFrame, popup.Card, popup.Body);
            var fullSize = Bounds(popup).Size;
            Click(popup.MiniButton);
            NextResizeFrame(popup);
            var miniScroll = (ScrollViewer)popup.MiniOutput.Template.FindName("PART_ContentHost", popup.MiniOutput);
            double initialViewport = miniScroll.ViewportHeight;
            Check(!popup.ResizeFrame.IsVisible && popup.MiniOutput.Text == popup.Output.Text &&
                popup.MiniCard.ActualWidth <= 424.5 && Math.Abs(initialViewport - 5 * TextBlock.GetLineHeight(popup.MiniOutput)) < 1,
                "long mini text should initially respect the automatic size limits");
            ExerciseGrips(popup.MiniResizeFrame, popup.MiniCard, miniScroll);

            // Commit a nonzero change before the next frame, then verify both remembered sizes.
            var mini = Bounds(popup);
            var miniGrip = (FrameworkElement)popup.MiniResizeFrame.Children[7];
            var anchor = Bounds(miniGrip).TopLeft;
            popup.BeginDrag(anchor, miniGrip);
            popup.MoveDrag(anchor + new Vector(44, 48));
            NextResizeFrame(popup);
            popup.MoveDrag(anchor + new Vector(52, 64));
            popup.EndDrag();
            NextResizeFrame(popup);
            var expandedMini = Bounds(popup);
            Check((expandedMini.TopLeft - mini.TopLeft).Length < 3 &&
                (expandedMini.BottomRight - mini.BottomRight - new Vector(52, 64)).Length < 3 &&
                miniScroll.ViewportHeight > initialViewport && !popup.IsDragging, "mini release dropped the final pointer");
            Click(popup.ExpandButton);
            NextResizeFrame(popup);
            Check(!popup.MiniResizeFrame.IsVisible && Bounds(popup).Size == fullSize,
                "resizing mini changed the original full window size");
            Click(popup.MiniButton);
            NextResizeFrame(popup);
            Check(Bounds(popup).Size == expandedMini.Size && miniScroll.ViewportHeight > initialViewport &&
                popup.MiniOutput.Text == popup.Output.Text, "mini lost its own size or content after switching views");
            // The real HWND is transparent and ignores hardware input. Exercise the footer's
            // WPF route without taking capture or touching the user's clipboard.
            popup.MiniOutput.Select(3, 5);
            var selection = popup.MiniOutput.SelectedText;
            var pointer = popup.PointToScreen(Mouse.GetPosition(popup));
            popup.MiniDragHandle.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
            Check(popup.IsDragging && !popup.MiniDragHandle.IsMouseCaptured, "mini footer did not arm the drag");
            var move = new Vector(36, 24);
            popup.MoveDrag(pointer + move);
            popup.EndDrag();
            NextResizeFrame(popup);
            Check((Bounds(popup).TopLeft - expandedMini.TopLeft - move).Length < 3 &&
                popup.MiniOutput.SelectedText == selection && selection.Length == 5 && !popup.IsDragging && !popup.IsActive,
                "mini footer drag must preserve the selected fragment and focus");
            Click(popup.ExpandButton);
            NextResizeFrame(popup);

            var grip = (FrameworkElement)popup.ResizeFrame.Children[0];
            var corner = Bounds(grip).TopLeft;
            var original = Bounds(popup);
            popup.BeginDrag(corner, grip);
            popup.MoveDrag(corner - new Vector(36, 28));
            NextResizeFrame(popup);
            popup.MoveDrag(corner + new Vector(37, 25));
            grip.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
                { RoutedEvent = Mouse.LostMouseCaptureEvent });
            popup.UpdateLayout();
            var resized = Bounds(popup);
            Check(!popup.IsDragging && popup.Card.Effect != null && popup.SizeToContent == SizeToContent.WidthAndHeight &&
                (resized.BottomRight - original.BottomRight).Length < 3 &&
                (resized.TopLeft - original.TopLeft - new Vector(37, 25)).Length < 3, "lost capture dropped pending resize");

            // The same translation should land at its custom sizes even after visiting Home.
            using var service = new TranslationEngines(
                new ApiKeyStore(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid()+".test-key")), new DeepSeekClient(new SampleApi()));
            var home = new Home(service)
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Opacity = 0,
                IsHitTestVisible = false, ShowActivated = false, ShowInTaskbar = false, ClosingApp = true
            };
            try
            {
                new SelectionTranslation(popup).MoveTo(home);
                home.Show();
                home.MoveTo(popup);
                NextResizeFrame(popup);
                var restored = Bounds(popup);
                Click(popup.MiniButton);
                NextResizeFrame(popup);
                Check(restored == resized && Bounds(popup).Size == expandedMini.Size,
                    $"Home round trip changed floating {resized} to {restored}, mini {expandedMini.Size} to {Bounds(popup).Size}");
                Click(popup.ExpandButton);
                NextResizeFrame(popup);
            }
            finally { home.Close(); }

            popup.BeginDrag(resized.TopLeft, grip);
            popup.MoveDrag(resized.TopLeft + new Vector(10000, 10000));
            NextResizeFrame(popup);
            Check(Math.Abs(popup.Card.ActualWidth - 312) < 1 && Math.Abs(popup.Card.ActualHeight - 150) < 1,
                "shrinking past the opposite corner must respect the minimum size");
            popup.Reset();
            Check(!popup.IsDragging && !popup.IsVisible && popup.SizeToContent == SizeToContent.WidthAndHeight &&
                popup.Card.Effect != null && double.IsNaN(popup.Card.Height), "reset while resizing left a manual surface");
            popup.Card.Visibility = Visibility.Visible;
            popup.Append("短译文");
            popup.Finish(new TranslationPlan());
            Click(popup.MiniButton);
            popup.Show();
            NextResizeFrame(popup);
            Check(popup.MiniCard.IsVisible && popup.MiniCard.ActualWidth < 424 && popup.MiniCard.ActualHeight < 100 &&
                popup.MiniOutput.Text == "短译文", "reset must restore mini auto-sizing for the next short translation");
        }
        finally { popup.Close(); }
    }
}
