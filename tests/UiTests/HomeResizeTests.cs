using QuickTranslate;
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

internal static partial class Program
{
    static void CheckHomeDivider(Home home)
    {
        var divider = home.PaneDivider;
        double Top(FrameworkElement item) => item.TranslatePoint(new Point(), home.ChromeRoot).Y;
        bool Hits(FrameworkElement item, double x, double y)
        {
            var point = item.TranslatePoint(new Point(x, y), home.ChromeRoot);
            var hit = VisualTreeHelper.HitTest(home.ChromeRoot, point)?.VisualHit;
            return hit != null && (hit == item || item.IsAncestorOf(hit));
        }
        void DragBy(int amount)
        {
            divider.RaiseEvent(new DragStartedEventArgs(0, 0));
            divider.RaiseEvent(new DragDeltaEventArgs(0, amount));
            home.UpdateLayout();
            divider.RaiseEvent(new DragCompletedEventArgs(0, amount, false));
        }
        double start = Top(divider), source = Top(home.CopySourceButton), action = Top(home.TranslateButton);
        double entry = home.Entry.ActualHeight, reply = home.ReplyScroller.ActualHeight;
        Check(divider.Cursor == Cursors.SizeNS && divider.ActualHeight >= 14 &&
            Hits(divider, 40, 2) && Hits(divider, 40, divider.ActualHeight - 2) &&
            Hits(home.TranslateButton, 20, home.TranslateButton.ActualHeight / 2),
            "divider needs a forgiving hit area that leaves the translate button clickable");
        DragBy(56);
        Check(Math.Abs(Top(divider) - start - 56) < 2 && Math.Abs(Top(home.CopySourceButton) - source - 56) < 2 &&
            Math.Abs(Top(home.TranslateButton) - action - 56) < 2 && Math.Abs(home.Entry.ActualHeight - entry - 56) < 2 &&
            Math.Abs(home.ReplyScroller.ActualHeight - reply + 56) < 2, "divider did not transfer space to the English editor");
        DragBy(-90);
        Check(Top(divider) < start - 30 && home.ReplyScroller.ActualHeight > reply + 30, "divider should also move up");
        DragBy(2000);
        Check(Top(divider) > start + 56 && home.ReplyScroller.ActualHeight >= 54, "dragging down hid the reply");
        DragBy(-2000);
        Check(Top(divider) < start - 56 && home.Entry.ActualHeight >= 48, "dragging up hid the source");
        DragBy((int)Math.Round(start - Top(divider)));
        Check(Math.Abs(Top(divider) - start) < 2, "divider could not return to the original position");
    }

    static void CheckHomeResize()
    {
        using var engines = new TranslationEngines(
            new ApiKeyStore(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid() + ".test-key")),
            new DeepSeekClient(new SampleApi()));
        var home = new Home(engines)
        {
            Opacity = 0, ShowActivated = false, ShowInTaskbar = false, IsHitTestVisible = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000
        };
        try
        {
            home.Show();
            void Layout(int width, int height = 620)
            {
                home.Width = width;
                home.Height = height;
                home.UpdateLayout();
            }
            var input = string.Concat(Enumerable.Repeat("Long paragraphs should reflow during a native resize. ", 56));
            var output = string.Concat(Enumerable.Repeat("调整窗口宽度时，译文应当及时换行。", 80));
            home.Entry.Text = input;
            home.Entry.Select(5, 10);
            home.Result.Text = output;
            Layout(550);
            NextResizeFrame(home);
            CheckHomeDivider(home);
            Check(home.Entry.Text == input && home.Entry.SelectedText == input.Substring(5, 10) &&
                home.Result.Text == output, "dragging the divider lost the text or selection");
            int entryChanges = 0, replyChanges = 0;
            home.Entry.SizeChanged += (_, e) => { if (e.WidthChanged) entryChanges++; };
            home.Result.SizeChanged += (_, e) => { if (e.WidthChanged) replyChanges++; };
            void Drag()
            {
                entryChanges = replyChanges = 0;
                for (int i = 1; i <= 65; i++) Layout(550 + i);
            }
            Drag();
            int oldEntry = entryChanges, oldReply = replyChanges;
            (Size, Size) Sizes() => (home.Entry.RenderSize, home.Result.RenderSize);
            var exact = Sizes();
            int[] path = [614, 613, 614, 617, 582, 558, 557, 559];
            var expected = path.Select(w => { Layout(w); return Sizes(); }).ToArray();
            Layout(550);
            home.SetTextResizing(true);
            Drag();
            Check(entryChanges == 0 && replyChanges == 0, "reflowed long text before a frame was ready");
            NextResizeFrame(home);
            Console.WriteLine($"Home 65 back-to-back width updates, editor {oldEntry} -> {entryChanges}, translation {oldReply} -> {replyChanges}");
            Check(entryChanges == 1 && replyChanges == 1 && Sizes() == exact,
                $"one reflow per burst at exact width: {Sizes()} expected {exact}");
            for (int i = 0; i < path.Length; i++)
            {
                Layout(path[i]);
                NextResizeFrame(home);
                Check(Sizes() == expected[i], $"dragging to {path[i]}: {Sizes()} expected {expected[i]}");
            }
            Layout(615);
            home.SetTextResizing(false);
            Layout(615);
            Check(Sizes() == exact && !home.EntryHost.ClipToBounds && !home.ReplyHost.ClipToBounds,
                "release must restore precise widths without waiting for a paint");
            NextResizeFrame(home);
            Check(Sizes() == exact, "stale queued resize after release");
            home.SetTextResizing(true);
            double entryHeight = home.Entry.ActualHeight, replyHeight = home.ReplyScroller.ActualHeight;
            Layout(510, 720);
            Check(home.Entry.ActualHeight > entryHeight && home.ReplyScroller.ActualHeight > replyHeight,
                "editor and reply must grow vertically during a corner drag");
            home.SetTextResizing(false);
            Layout(510, 720);
            Check(home.Entry.Text == input && home.Entry.SelectedText == input.Substring(5, 10) &&
                home.Result.Text == output, "resizing lost the source, selection or reply");
            home.Entry.Text = "Short draft";
            home.Result.Text = "短译文";
            Layout(553);
            var shortExact = (home.Entry.RenderSize, home.Result.RenderSize);
            Layout(550);
            home.SetTextResizing(true);
            double entry = home.Entry.ActualWidth;
            Layout(553);
            Check(home.Entry.ActualWidth > entry && (home.Entry.RenderSize, home.Result.RenderSize) == shortExact,
                "short text should follow exact widths even at fractional DPI");
            home.SetTextResizing(false);
        }
        finally { home.ClosingApp = true; home.Close(); }
    }
}
