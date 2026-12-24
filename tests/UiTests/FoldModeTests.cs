using QuickTranslate;
using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

internal static partial class Program
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);

    private static bool? AppCloaked(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            // DWMWA_CLOAKED can include independent shell and owner flags.
            return DwmGetWindowAttribute(hwnd, 14, out int flags, sizeof(int)) == 0 ? (flags & 1) != 0 : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    // Native HWNDs are needed for PointToScreen and the per-monitor physical-pixel
    // animation surface. Use only fixture text, non-activating small windows, and
    // no mouse input. The ordinary off-screen test suite never runs this check.
    static void CheckFoldModes()
    {
        var area = SystemParameters.WorkArea;
        if (!SystemParameters.ClientAreaAnimation || !Environment.UserInteractive || area.Width < 400 || area.Height < 300)
        {
            Console.WriteLine("Fold HWND checks skipped: animation disabled or interactive desktop unavailable.");
            return;
        }

        static void FlushWindow(Window window)
        {
            window.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
        }

        static Window? Layer() => Application.Current.Windows.OfType<Window>()
            .SingleOrDefault(w => w.Content is FoldTransition);

        // Sample the actual composition at deterministic times. Do not depend
        // on refresh rate or the dispatcher delivering a timer at a given frame.
        static FoldTransition.Snapshot Frame(Window layer, double progress)
        {
            var scene = (FoldTransition)layer.Content;
            scene.Progress = progress;
            scene.InvalidateVisual();
            layer.UpdateLayout();
            return FoldTransition.Capture(layer)!;
        }

        static Color At(FoldTransition.Snapshot shot, Window window)
        {
            var point = window.PointToScreen(new Point(12, 10)) - shot.Bounds.TopLeft;
            var pixel = new byte[4];
            shot.Bitmap.CopyPixels(new Int32Rect((int)point.X, (int)point.Y, 1, 1), pixel, 4, 0);
            return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
        }

        static (double Area, Point Center) Footprint(FoldTransition.Snapshot shot)
        {
            var image = shot.Bitmap;
            var bytes = new byte[image.PixelWidth * image.PixelHeight * 4];
            image.CopyPixels(bytes, image.PixelWidth * 4, 0);
            long sum = 0, x = 0, y = 0;
            for (int i = 3; i < bytes.Length; i += 4)
            {
                var alpha = bytes[i];
                sum += alpha;
                x += alpha * (i / 4 % image.PixelWidth);
                y += alpha * (i / 4 / image.PixelWidth);
            }
            return (sum / 255d, shot.Bounds.TopLeft + new Vector((double)x / sum, (double)y / sum));
        }

        Window Fixture(double left, double top, double opacity, string content) => new()
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true,
            WindowStartupLocation = WindowStartupLocation.Manual,
            ShowInTaskbar = false, ShowActivated = false, IsHitTestVisible = false,
            ResizeMode = ResizeMode.NoResize, Background = Brushes.Transparent,
            Width = 150, Height = 60, Left = left, Top = top, Opacity = opacity,
            Content = new Border
            {
                Background = Brushes.White, CornerRadius = new CornerRadius(8),
                BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1),
                Child = new TextBlock { Text = content, Margin = new Thickness(12), Foreground = Brushes.Black }
            }
        };
        // Snapshots render the client visuals independently of native opacity;
        // keep the real fixtures nearly invisible while testing exact restoration.
        var source = Fixture(area.Right - 350, area.Bottom - 85, .09, "Fold source");
        var destination = Fixture(area.Right - 170, area.Bottom - 85, .12, "Fold target");
        var popup = new Overlay
        {
            AnimateModeChanges = true, Opacity = .07, IsHitTestVisible = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = area.Right - 360, Top = area.Bottom - 220
        };

        try
        {
            ModeTransition.Cancel();
            source.Show();
            FlushWindow(source);
            bool canCheckCloak = AppCloaked(source).HasValue;
            bool CloakMatches(Window window, bool expected) => !canCheckCloak || AppCloaked(window) == expected;
            var before = FoldTransition.Capture(source);
            if (before == null)
            {
                Console.WriteLine("Fold HWND checks skipped: no usable snapshot on this desktop.");
                return;
            }
            Check(before.Bitmap.IsFrozen && before.Bitmap.PixelWidth > 0 && before.Bitmap.PixelHeight > 0 &&
                (before.Bounds.TopLeft - source.PointToScreen(new Point())).Length <= 2 &&
                Math.Abs(before.Bounds.Width - before.Bitmap.PixelWidth) <= 2 &&
                Math.Abs(before.Bounds.Height - before.Bitmap.PixelHeight) <= 2,
                "source fold snapshot must preserve the physical-pixel size and screen origin");
            Check(!ModeTransition.IsRunning, "capturing a fold snapshot must not start a transition");
            bool concealedAtShow = false, coveredAtHide = false;
            source.IsVisibleChanged += (_, _) =>
            {
                if (!source.IsVisible)
                    coveredAtHide = Layer() is { IsVisible: true, IsActive: false, IsHitTestVisible: false }
                        && CloakMatches(source, true);
            };
            destination.IsVisibleChanged += (_, _) =>
            {
                if (destination.IsVisible) concealedAtShow = destination.Opacity == 0 && CloakMatches(destination, true);
            };
            ModeTransition.Switch(source, destination, () =>
            {
                source.Hide();
                destination.Show();
            });
            if (!ModeTransition.IsRunning)
            {
                Check(destination.IsVisible && destination.Opacity == .12 && CloakMatches(destination, false),
                    "unavailable fold playback must immediately reveal the destination");
                Console.WriteLine("Fold renderer startup skipped: no animation surface on this desktop.");
                return;
            }
            Check(concealedAtShow && destination.IsVisible && destination.Opacity == 0 &&
                CloakMatches(destination, true) && !destination.IsActive,
                "the destination must be cloaked before Show and stay concealed throughout the fold");
            Check(coveredAtHide && CloakMatches(source, false),
                "the source must be cloaked under the cover until hidden, then released");
            var layer = Layer()!;
            var start = Frame(layer, 0);
            Check(At(start, source) == Colors.White && At(start, destination).A == 0,
                "the first frame must show the old view alone");
            // Sample projected pixels, not the angle. The old easing barely
            // changed the sheet during the first and last tenth of the turn.
            var startArea = Footprint(start).Area;
            var early = Footprint(Frame(layer, .1)).Area / startArea;
            Check(early is > .80 and < .96, $"the sheet must start folding gradually, area ratio {early}");
            var middle = Frame(layer, .5).Bitmap;
            var pixels = new byte[middle.PixelWidth * middle.PixelHeight * 4];
            middle.CopyPixels(pixels, middle.PixelWidth * 4, 0);
            // A folded sheet retains most of its width, with a narrow shaded
            // crease. Ignore the translucent shadow when measuring its extent.
            int left = middle.PixelWidth, right = -1, top = middle.PixelHeight, bottom = -1, shaded = 0;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i + 3] < 180) continue;
                int x = i / 4 % middle.PixelWidth, y = i / 4 / middle.PixelWidth;
                left = Math.Min(x, left);
                right = Math.Max(x, right);
                top = Math.Min(y, top);
                bottom = Math.Max(y, bottom);
                if (pixels[i + 3] - pixels[i + 2] > 22) shaded++;
            }
            Check(right - left + 1 >= before.Bounds.Width * .65 && bottom - top + 1 <= before.Bounds.Height * .5 &&
                shaded > 25, "the folded sheet must retain its width and show crease shading at the midpoint");
            Check(At(Frame(layer, .8), source).A == 0 && CloakMatches(destination, true),
                "unfolding must not paint the old window again or uncloak the target early");
            ((Border)destination.Content).Background = Brushes.DarkBlue;
            destination.UpdateLayout();
            var expanding = Frame(layer, .9);
            var late = Footprint(expanding).Area / startArea;
            Check(late is > .80 and < .96 && Math.Abs(early - late) < .04,
                $"similar sized windows must unfold as smoothly as they fold, area ratios {early}, {late}");
            var live = At(expanding, destination);
            Check(live.B > live.R + 60 && live.A > 180,
                $"the retained incoming texture must reflect a visual change before landing, got {live}");
            var end = Frame(layer, 1);
            Check(At(end, destination) == Colors.DarkBlue && At(end, source).A == 0,
                "the final frame must draw the live target, including changes after the transition began");
            ModeTransition.Cancel();
            Check(!ModeTransition.IsRunning && destination.IsVisible && destination.Opacity == .12 &&
                CloakMatches(destination, false) && Layer() == null,
                "cancellation must restore the exact pre-animation opacity and remove the fold surface");

            // Change both position and height one tick before the handoff.
            // Use the same renderer without a running clock to inspect the exact frames.
            var motion = new FoldTransition(before);
            Check(motion.SetDestination(destination), "a visible target must be measurable");
            // A few more lines below the same top-left corner should not send
            // the whole animation window through a native move and cover pass.
            var origin = motion.RequiredBounds.TopLeft;
            destination.Height += 100;
            FlushWindow(destination);
            motion.Advance(.25);
            Check(motion.RequiredBounds.TopLeft == origin && motion.TargetBounds.Height > before.Bounds.Height,
                "ordinary wrapping must leave the animation layer origin unchanged");
            destination.Height -= 100;
            FlushWindow(destination);
            motion.Advance(.5);
            motion.Advance(.97);
            var previous = motion.TargetBounds;
            destination.Left -= 85;
            destination.Top -= 65;
            destination.Height += 40;
            FlushWindow(destination);
            motion.Advance(1);
            var settling = motion.CaptureFrame()!.Bounds;
            Check(!motion.HasLanded && settling.X < previous.X && settling.X > motion.TargetBounds.X &&
                settling.Height > previous.Height && settling.Height < motion.TargetBounds.Height,
                "a late wrap or anchor change must move through an intermediate rectangle");
            motion.Advance(1.25);
            Check(motion.HasLanded && motion.CaptureFrame()!.Bounds == motion.TargetBounds,
                "the final picture must settle exactly onto the new physical bounds");

            // Expanding to the left or upward used to move the previous bitmap
            // to the target origin for a frame. Inspect both HWNDs before the
            // first compositor callback, including interruption during this gap.
            int windowsBeforeMove = Application.Current.Windows.Count;
            var oldOrigin = destination.PointToScreen(default);
            ModeTransition.Switch(destination, source, () => { destination.Hide(); source.Show(); });
            var shared = Layer();
            var still = Application.Current.Windows.OfType<Window>()
                .SingleOrDefault(w => w.IsVisible && w.Content is Image && !w.IsHitTestVisible);
            Check(shared != null && CloakMatches(shared, true) && still != null &&
                (still.PointToScreen(default) - oldOrigin).Length <= 2 && !still.IsActive,
                "the old image must stay at its original coordinates while the animation window moves");
            ModeTransition.Switch(source, destination, () =>
            {
                Check(source.Opacity == 0 && destination.Opacity == 0 &&
                    CloakMatches(source, true) && CloakMatches(destination, true),
                    "switching back across HWNDs must not reveal the intermediate view");
                source.Hide();
                destination.Show();
            });
            Check(shared != null && shared == Layer() && source.Opacity == .09 && destination.Opacity == 0 &&
                CloakMatches(source, false) && CloakMatches(destination, true),
                "the hidden source must regain its opacity while the new target is still concealed");
            ModeTransition.Cancel();
            Check(Layer() == null && destination.Opacity == .12 && CloakMatches(destination, false) &&
                Application.Current.Windows.Count == windowsBeforeMove,
                "a cross-window reversal must leave no layer or hidden target after cancellation");

            // Closing a no-taskbar HWND can synchronously cause a DPI/size
            // notification. Re-enter cleanup while WPF still owns WM_CLOSE.
            int closeCalls = 0;
            InvalidOperationException? repeatedClose = null;
            Until(() =>
            {
                ModeTransition.Switch(destination, source, () => { destination.Hide(); source.Show(); });
                var cover = Application.Current.Windows.OfType<Window>()
                    .Single(w => w.IsVisible && w.Content is Image && !w.IsHitTestVisible);
                cover.Closing += (_, _) =>
                {
                    closeCalls++;
                    try { ModeTransition.Cancel(); }
                    catch (InvalidOperationException ex) { repeatedClose = ex; }
                };
            }, () => !ModeTransition.IsRunning);
            Check(closeCalls == 1 && repeatedClose == null && source.IsVisible && source.Opacity == .09 &&
                CloakMatches(source, false) && Layer() == null && Application.Current.Windows.Count == windowsBeforeMove,
                $"nested cover cleanup must restore the live window exactly once: {repeatedClose?.Message}");
            source.Hide();
            destination.Show();
            FlushWindow(destination);

            bool revealedBeforeClose = false;
            Until(() =>
            {
                ModeTransition.Switch(destination, source, () =>
                {
                    destination.Hide();
                    source.Show();
                });
                Check(ModeTransition.IsRunning, "a second fold transition should be able to start");
                Layer()!.Closed += (_, _) => revealedBeforeClose = source.Opacity == .09 && CloakMatches(source, false);
            }, () => !ModeTransition.IsRunning);
            Check(revealedBeforeClose && source.IsVisible && source.Opacity == .09 &&
                Application.Current.Windows.Count == windowsBeforeMove,
                "natural completion must reveal the original live window with its unchanged opacity");

            var failure = new InvalidOperationException("simulated transfer failure");
            int calls = 0;
            try { ModeTransition.Switch(source, source, () => { calls++; throw failure; }); }
            catch (InvalidOperationException ex) when (ex == failure) { }
            Check(calls == 1 && source.Opacity == .09 && CloakMatches(source, false) && Layer() == null && !ModeTransition.IsRunning,
                "a failed transfer must run only once and restore both the surface and the original opacity");
            try { ModeTransition.Switch(source, destination, () => throw failure); }
            catch (InvalidOperationException ex) when (ex == failure) { }
            Check(source.IsVisible && !destination.IsVisible && destination.Opacity == .12 &&
                CloakMatches(source, false) && CloakMatches(destination, false) && Layer() == null && !ModeTransition.IsRunning,
                "if a cross-window transfer throws, neither handle can retain the transition cloak");
            source.Hide();

            // Exercise the real Mini/Expand event handlers while an incoming
            // streaming fragment changes the destination during the animation.
            const string original = "Fold mode fixture only.";
            const string prefix = "折纸模式";
            const string suffix = "测试。";
            popup.Chip.Visibility = Visibility.Collapsed;
            popup.Card.Visibility = Visibility.Visible;
            popup.Original.Text = original;
            popup.ApplyCardSize(320, 150, area.Width, area.Height);
            popup.Append(prefix);
            popup.Show();
            FlushWindow(popup);
            bool resized = false, concealedAtResize = true;
            popup.SizeChanged += (_, _) =>
            {
                if (!popup.IsMini) return;
                resized = true;
                concealedAtResize &= popup.Opacity == 0 && CloakMatches(popup, true);
            };
            Click(popup.MiniButton);
            Check(ModeTransition.IsRunning && resized && concealedAtResize,
                "the real mini-mode button must conceal the window before resizing the existing HWND");
            Check(popup.IsMini && popup.IsVisible && popup.Original.Text == original && popup.MiniOutput.Text == prefix,
                "mini mode must switch synchronously and retain the same original/streaming preview");
            popup.Append(suffix);
            popup.Finish(new TranslationPlan(Direct: prefix + suffix));
            Check(popup.Output.Text == prefix + suffix && popup.MiniOutput.Text == prefix + suffix && popup.CopyButton.IsEnabled,
                "a live translation fragment must survive fold animation without duplicate or missing text");
            popup.UpdateLayout();
            var contracting = Layer()!;
            var midway = (FoldTransition)contracting.Content;
            midway.Progress = .5;
            var folded = Footprint(midway.CaptureFrame()!);
            Click(popup.ExpandButton);
            Check(Layer() != null && !popup.IsMini && popup.IsVisible && popup.Original.Text == original && popup.Output.Text == prefix + suffix &&
                popup.CopyButton.IsEnabled, "expanding during a fold must preserve live content");
            var reversed = Footprint(Frame(Layer()!, 0));
            Check(folded.Area > 0 && Math.Abs(reversed.Area - folded.Area) < folded.Area * .05 &&
                (folded.Center - reversed.Center).Length < 2,
                $"a reversal must preserve the folded sheet's opacity and position, got {folded} -> {reversed}");
            Check(Layer() == contracting && popup.Opacity == 0 && CloakMatches(popup, true),
                "a rapid reversal should reuse the surface without revealing the intermediate window");
            ModeTransition.Cancel();
            Check(!ModeTransition.IsRunning && popup.Opacity == .07 && CloakMatches(popup, false),
                "reversing/cancelling an overlay animation must restore its original opacity");

            // The old implementation kept a snapshot of the single line, then
            // jumped to the final multiline layout after removing the layer.
            FoldTransition? scene = null;
            Rect initial = Rect.Empty;
            Until(() =>
            {
                Click(popup.MiniButton);
                scene = (FoldTransition)Layer()!.Content;
                initial = scene.TargetBounds;
                popup.Append(new string('译', 150));
                popup.Left -= 70;
                popup.Top -= 35;
                popup.UpdateLayout();
            }, () => !ModeTransition.IsRunning);
            var final = new Rect(popup.PointToScreen(default),
                popup.PointToScreen(new Point(popup.ActualWidth, popup.ActualHeight)));
            Check(final.Height > initial.Height && final.Left != initial.Left && scene!.TargetBounds == final &&
                scene.Progress == 1 && popup.Opacity == .07 && CloakMatches(popup, false) && Layer() == null,
                "the last rendered frame must land at the updated text size and screen position");
        }
        finally
        {
            ModeTransition.Cancel();
            popup.Close();
            source.Close();
            destination.Close();
        }
    }
}
