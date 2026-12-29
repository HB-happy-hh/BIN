using QuickTranslate;
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Glyph = System.Windows.Shapes.Path;

internal static partial class Program
{
    static void CheckHomeCopy()
    {
        using var engines = new TranslationEngines(
            new ApiKeyStore(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid() + ".test-key")),
            new DeepSeekClient(new SampleApi()));
        // Use the actual click handlers without replacing the desktop clipboard.
        string? copied = null;
        bool busy = false;
        var home = new Home(engines, text =>
        {
            if (busy) return "复制失败，重试";
            copied = text;
            return "已复制";
        });
        var source = home.CopySourceButton;
        var result = home.CopyResultButton;
        bool Icon(Button button, string key) => button.Content is Glyph path &&
            path.Data == home.FindResource(key) && path.Stroke != null && path.ActualWidth > 0;
        Rect Bounds(FrameworkElement e) => new(e.TranslatePoint(new Point(), home.ChromeRoot), e.RenderSize);
        try
        {
            Check(!source.IsEnabled && !result.IsEnabled, "empty text should not be copied");
            home.Entry.Text = "  " + string.Concat(Enumerable.Repeat("Copy the entire paragraph.\r\n", 20)) + "  ";
            home.Entry.Select(2, 4);
            home.Append("  尚未完成");
            home.Result.Select(2, 4);
            home.Append("的 translation。 ");
            Check(home.Result.IsReadOnly && home.Result.SelectedText == "尚未完成" &&
                System.Windows.Input.ApplicationCommands.Copy.CanExecute(null, home.Result) &&
                !System.Windows.Input.ApplicationCommands.Cut.CanExecute(null, home.Result),
                "a streamed translation should remain selectable and read-only");
            Click(result);
            Check(source.IsEnabled && !result.IsEnabled && copied == null, "partial result reached clipboard");
            home.Finish(new TranslationPlan());
            Check(home.Result.SelectedText == "尚未完成" && home.Entry.SelectedText == "Copy",
                "trimming a result must keep both selections");
            var translation = string.Join("\n", Enumerable.Repeat("本段译文应当完整复制。", 20));
            home.Result.Text = translation;
            home.Finish(new TranslationPlan(Detail: "附注不应进入剪贴板。"));
            foreach (int width in new[] { 474, 550 })
            {
                Save(home, width, 520, $"home-copy-{width}.png");
                var top = Bounds(source);
                var bottom = Bounds(result);
                var translate = Bounds(home.TranslateButton);
                var clear = home.ClearButton;
                Check(clear.Content is Glyph clearIcon && clearIcon.Data != null && clearIcon.Stroke != null &&
                    Math.Abs(clearIcon.ActualWidth - 18) <= .5 && Math.Abs(clearIcon.ActualHeight - 18) <= .5 &&
                    source.Content is Glyph copyIcon && clearIcon.ActualWidth > copyIcon.ActualWidth &&
                    Math.Abs(Bounds(clear).Right - top.Right) <= 1,
                    "clear control must use a larger outlined icon aligned with the right-side copy controls");
                Check(Equals(clear.ToolTip, "清空") &&
                    System.Windows.Automation.AutomationProperties.GetName(clear) == "清空" &&
                    ToolTipService.GetInitialShowDelay(clear) == 450,
                    "clear icon must provide a delayed explanatory hover tooltip and accessible name");
                // WPF rounds each pane independently at fractional desktop scaling.
                var pixel = 1 / System.Windows.Media.VisualTreeHelper.GetDpi(home).DpiScaleX;
                Check(Icon(source, "CopyGlyph") && Icon(result, "CopyGlyph") &&
                    top.Width >= 28 && Math.Abs(top.Left - bottom.Left) <= pixel + 1e-6 && width - top.Right <= 28 &&
                    top.Top >= Bounds(home.EntryHost).Bottom && top.Bottom + 7 <= translate.Top &&
                    width - translate.Right <= 28 &&
                    bottom.Top >= Bounds(home.ReplyScroller).Bottom && 520 - bottom.Bottom <= 25 &&
                    home.ReplyScroller.ScrollableHeight > 0,
                    $"copy controls must align below the text, source above the divider. Source {top}, result {bottom}, translate {translate}, input {Bounds(home.EntryHost)}, reply {Bounds(home.ReplyScroller)}");
            }
            Click(source);
            Check(copied == home.Entry.Text && home.Entry.SelectedText == "Copy" && Icon(source, "TickGlyph"),
                "source copy should preserve whitespace and ignore selection");
            Click(result);
            Check(copied == translation && Icon(result, "TickGlyph") && Icon(source, "CopyGlyph") &&
                Equals(source.ToolTip, "复制原文"), "copy only the translation and reset source feedback");
            busy = true;
            Until(() => Click(source), () => Icon(source, "CopyGlyph"));
            Check(copied == translation && Equals(source.ToolTip, "复制原文"), "recover from clipboard contention");
            Click(source);
            Check(Icon(source, "CopyFailedGlyph") && Equals(source.ToolTip, "复制失败，重试"), "copy failure feedback");
            Click(home.ClearButton);
            Check(home.Entry.Text.Length == 0 && home.Result.Text.Length == 0 &&
                !source.IsEnabled && !result.IsEnabled && Icon(source, "CopyGlyph"),
                "clear icon must clear both text panes and reset copy state");
        }
        finally { home.ClosingApp = true; home.Close(); }
    }
}
