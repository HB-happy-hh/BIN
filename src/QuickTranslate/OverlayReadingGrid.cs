using System;
using System.Windows;
using System.Windows.Controls;

namespace QuickTranslate;

// Give the star rows a finite height even when the floating window sizes to content.
// The splitter changes the distribution, never the card's automatic height.
public sealed class OverlayReadingGrid : Grid
{
    private const int PreviewLines = 5;
    internal Overlay View { get; set; } = null!;

    protected override Size MeasureOverride(Size available)
    {
        if (!double.IsNaN(View.Card.Height)) return base.MeasureOverride(available);

        double line = TextBlock.GetLineHeight(View.Output);
        var limit = new Size(available.Width, Math.Min(available.Height, PreviewLines * line));
        if (View.OriginalBox.Visibility != Visibility.Visible) return base.MeasureOverride(limit);

        View.Body.Measure(limit);
        double top = Math.Max(line, View.Body.DesiredSize.Height);
        double originalLine = TextBlock.GetLineHeight(View.Original);
        double bottom;
        if (View.Output.Visibility == Visibility.Visible && View.Output.Text.Length > 0)
        {
            int lines = Math.Clamp((int)Math.Round(View.Output.DesiredSize.Height / line), 1, PreviewLines);
            bottom = lines * originalLine;
        }
        else
        {
            // A draft or an error has no translation to count yet.
            View.Original.Measure(new Size(available.Width, PreviewLines * originalLine));
            bottom = Math.Max(originalLine, View.Original.DesiredSize.Height);
        }
        double height = Math.Min(available.Height, top + View.ReadingDivider.Height + bottom);
        var measured = base.MeasureOverride(new Size(available.Width, height));
        return new Size(measured.Width, height);
    }
}
