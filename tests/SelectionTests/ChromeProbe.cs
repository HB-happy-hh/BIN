using System;
using System.Windows;
using System.Windows.Automation;
using QuickTranslate;

internal static class ChromeProbe
{
    public static int Read(nint window, int process)
    {
        bool Valid() => NativeSelection.Pid(window) == process;
        if (!Valid()) return 10;
        var cache = SelectionProvider.Metadata();
        using var activation = cache.Activate();
        var root = AutomationElement.FromHandle(window);
        if (!root.Current.Name.StartsWith("QT_SYNTHETIC_CONTEXT_", StringComparison.Ordinal)) return 11;
        var docs = root.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
        foreach (AutomationElement doc in docs)
        {
            if (!doc.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) continue;
            var ranges = ((TextPattern)pattern).GetSelection();
            if (ranges is not { Length: 1 } || ranges[0].GetText(12) != "window") continue;
            var range = ranges[0];
            var rects = range.GetBoundingRectangles();
            if (rects.Length == 0) continue;
            Rect box = rects[0];
            var mid = new Point(box.X + box.Width / 2, box.Y + box.Height / 2);
            static string Flag(object v) => v is bool b ? b.ToString() : "unknown";
            Console.WriteLine($"ReadOnly={Flag(range.GetAttributeValue(TextPattern.IsReadOnlyAttribute))} " +
                $"Hidden={Flag(range.GetAttributeValue(TextPattern.IsHiddenAttribute))} " +
                $"Password={Flag(doc.GetCachedPropertyValue(AutomationElement.IsPasswordProperty,true))} " +
                $"Children={range.GetChildren()?.Length}");
            bool attempted = false;
            var snapshot = SelectionProvider.ReadTargets(window, process, mid, "chrome", Valid, cache,
                doc, doc, out _, _ => attempted = true);
            Console.WriteLine($"Selection={snapshot?.RawText == "window"} Attempted={attempted} " +
                $"ExpectedContext={snapshot?.Context == "The TCP window controls unacknowledged data"}");
            if (snapshot?.RawText != "window") return 12;
            return snapshot.Context == "The TCP window controls unacknowledged data" ? 0 : 13;
        }
        Console.WriteLine($"No matching range. Documents={docs.Count}");
        return 14;
    }
}
