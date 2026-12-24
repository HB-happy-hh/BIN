using System;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;

namespace QuickTranslate;

internal static partial class SelectionText
{
    public const int MaxUnits = 8192;
    public const string TooLong = "选区过长，请缩短后重试。";
    public const string LayoutRisk = "选区可能跨栏，请只选择一栏中的连续文字。";

    [GeneratedRegex(@"^(?:[a-z][a-z0-9+.-]*://\S+|(?:www\.|mailto:)\S+|[^\s@]+@[^\s@]+\.[^\s@]+|(?:[a-z]:[\\/]|\\\\|/|\.\.?[\\/]|~[\\/]).+|[^\s/\\]+[\\/](?:\S*[\\/]\S+|\S+\.\w+)|(?:[\w-]+\.)+(?:[a-z]{2,24})(?::\d+)?(?:[/?#]\S*)?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Address();

    [GeneratedRegex(@"^(?:[-•*▪‣]|\d+[.)]|\([a-z0-9]+\)|\[\d+\])\s", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ListMarker();

    public static bool IsCandidate(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        string value = text.Trim();
        if (Address().IsMatch(value)) return false;

        int words = 0, han = 0;
        bool inWord = false;
        foreach (var c in value)
        {
            bool latin = char.IsAsciiLetter(c);
            if (latin && !inWord) words++;
            if (c is >= '\u3400' and <= '\u4dbf' or >= '\u4e00' and <= '\u9fff' or >= '\uf900' and <= '\ufaff') han++;
            inWord = latin;
        }
        return words > han;
    }

    // Keep the original snapshot untouched. Only unambiguous PDF wraps are joined.
    public static string Prepare(string text, bool pdf)
    {
        string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (!pdf || !normalized.Contains('\n')) return normalized;
        string[] lines = normalized.Split('\n');
        var output = new StringBuilder(normalized.Length);
        for (int i = 0; i < lines.Length; i++)
        {
            string current = lines[i].Trim();
            if (i > 0)
            {
                string previous = lines[i - 1].Trim();
                if (!CanJoin(previous, current)) output.Append('\n');
                else if (!previous.EndsWith('-')) output.Append(' ');
            }
            output.Append(current);
        }
        return output.ToString();
    }

    private static bool CanJoin(string previous, string next)
    {
        if (previous.Length == 0 || next.Length == 0 || ListMarker().IsMatch(next)) return false;
        if (previous.IndexOfAny(['=', '∑', '∫', '±']) >= 0 || next.IndexOfAny(['=', '∑', '∫', '±']) >= 0)
            return false;
        if (previous.EndsWith('-'))
            return previous.Length > 1 && char.IsAsciiLetterOrDigit(previous[^2]) && char.IsAsciiLetterOrDigit(next[0]);
        return (char.IsAsciiLetterOrDigit(previous[^1]) || previous[^1] is ',' or ')' or ']')
               && (char.IsAsciiLetterLower(next[0]) || char.IsAsciiDigit(next[0]));
    }

    public static SelectionSnapshot? Create(nint window, int pid, string id, string text, bool pdf,
        Rect[] lines, Point point, double scale, Point? dragStart = null)
    {
        if (!IsCandidate(text)) return null;
        Rect bounds = Rect.Empty, anchor = Rect.Empty, previous = Rect.Empty, first = Rect.Empty;
        double nearest = double.PositiveInfinity;
        string? warning = text.Length > MaxUnits ? TooLong : null;
        foreach (Rect line in lines)
        {
            if (line.IsEmpty || line.Width <= 0 || line.Height <= 0 ||
                !double.IsFinite(line.Left) || !double.IsFinite(line.Top) ||
                !double.IsFinite(line.Right) || !double.IsFinite(line.Bottom)) continue;
            if (first.IsEmpty) first = line;
            bounds.Union(line);
            double dx = Math.Max(0, Math.Max(line.Left - point.X, point.X - line.Right));
            double dy = Math.Max(0, Math.Max(line.Top - point.Y, point.Y - line.Bottom));
            double distance = dx * dx + dy * dy;
            if (distance < nearest)
            {
                nearest = distance;
                anchor = line;
            }
            if (pdf && !previous.IsEmpty)
            {
                // Column-major extraction jumps upwards; row-major extraction leaves a gutter.
                double height = Math.Max(previous.Height, line.Height);
                if (line.Top < previous.Top - 0.8 * height ||
                    (Math.Abs(line.Top - previous.Top) < 0.5 * height &&
                     line.Left - previous.Right > Math.Max(48 * scale, 3 * height)))
                    warning ??= LayoutRisk;
            }
            previous = line;
        }
        if (anchor.IsEmpty) return null;
        // A browser extends a drag into the blank space following the last
        // character. Confirm the opposite endpoint before accepting that space.
        // A short final line can even be farther from the pointer than the row above.
        if (!pdf && dragStart is Point down &&
            TryEndpoint(first, previous, bounds, down, point, scale, out Rect endpoint))
            anchor = endpoint;
        else if (nearest > Math.Pow(32 * scale, 2)) return null;
        return new SelectionSnapshot(window, pid, id, warning is null ? text : "", bounds, anchor,
            warning, warning is null ? Prepare(text, pdf) : "");
    }

    private static bool TryEndpoint(Rect first, Rect last, Rect bounds, Point down, Point up,
        double scale, out Rect anchor)
    {
        anchor = Rect.Empty;
        bool OnRow(Point p, Rect r) => p.Y >= r.Top - 12 * scale && p.Y <= r.Bottom + 12 * scale;
        bool forward = OnRow(down, first) && Math.Abs(down.X - first.Left) <= 24 * scale &&
                       OnRow(up, last) && up.X >= last.Right;
        bool backward = OnRow(down, last) && Math.Abs(down.X - last.Right) <= 24 * scale &&
                        OnRow(up, first) && up.X <= first.Left;
        if (!forward && !backward) return false;
        var edge = forward ? last : first;
        if (up.X < Math.Min(bounds.Left - 32 * scale, edge.Left - 480 * scale) ||
            up.X > Math.Max(bounds.Right + 32 * scale, edge.Right + 480 * scale)) return false;
        anchor = edge;
        return true;
    }
}
