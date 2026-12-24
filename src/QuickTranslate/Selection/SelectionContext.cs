using System;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using static System.Windows.Automation.Text.TextPatternRangeEndpoint;

namespace QuickTranslate;

internal static class SelectionContext
{
    internal const int Radius = 100;
    private const string Boundaries = ".!?。！？\r\n\t\v\f\u0085\u2028\u2029\ufffc";

    internal static bool IsShortPhrase(string text)
    {
        if (text.Length is 0 or > 64 || !SelectionText.IsCandidate(text)) return false;
        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is 0 or > 5) return false;
        foreach (string word in words)
        {
            bool letter = false;
            foreach (char c in word)
            {
                if (char.IsAsciiLetter(c)) letter = true;
                else if (!char.IsAsciiDigit(c) && c is not ('-' or '\'' or '’' or '+' or '#' or '_'))
                    return false;
            }
            if (!letter) return false;
        }
        return true;
    }

    // A document may contain an editable child even when the document itself is read-only.
    internal static bool AllowsControl(ControlType type, object password, string? className)
    {
        if (password is true || type == ControlType.Edit || type == ControlType.ComboBox ||
            type == ControlType.Spinner || type == ControlType.DataItem) return false;
        if (type == ControlType.Document && password is not false) return false;
        if (className == null) return true;
        return !className.Contains("password", StringComparison.OrdinalIgnoreCase)
            && !className.Contains("input", StringComparison.OrdinalIgnoreCase)
            && !className.Contains("textbox", StringComparison.OrdinalIgnoreCase)
            && !className.Contains("textarea", StringComparison.OrdinalIgnoreCase)
            && !className.Contains("textfield", StringComparison.OrdinalIgnoreCase)
            && !className.Contains("edit", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool AllowsRange(object readOnly, object hidden, int childCount)
        => readOnly is true && hidden is false && childCount == 0;

    internal static SelectionSnapshot TryAttach(SelectionSnapshot snapshot, AutomationElement target,
        AutomationElement? focused, AutomationElement? hit, TextPatternRange selected, Func<bool> live)
    {
        try
        {
            if (!IsShortPhrase(snapshot.RawText) || !live() || target.Cached.ControlType != ControlType.Document ||
                focused is null || !Automation.Compare(target, focused) ||
                (hit != null && !Automation.Compare(target, hit))) return snapshot;

            var context = ReadLine(selected, snapshot.RawText, live);
            return context == null || !live() ? snapshot : snapshot with { Context = context };
        }
        catch (Exception)
        {
            // Providers may not support line units, attributes or range cloning. Keep the selection.
            return snapshot;
        }
    }

    private static bool SafeRange(TextPatternRange range) =>
        AllowsRange(range.GetAttributeValue(TextPattern.IsReadOnlyAttribute),
            range.GetAttributeValue(TextPattern.IsHiddenAttribute), range.GetChildren()?.Length ?? -1);

    private static string? ReadLine(TextPatternRange original, string selected, Func<bool> live)
    {
        if (!SafeRange(original) || !live()) return null;
        // Expand a clone only for endpoint comparisons. Never read all the text in a line/document.
        var line = original.Clone();
        line.ExpandToEnclosingUnit(TextUnit.Line);
        if (line.CompareEndpoints(Start, original, Start) > 0 ||
            line.CompareEndpoints(End, original, End) < 0 || !live()) return null;

        var bounded = original.Clone();
        int left = bounded.MoveEndpointByUnit(Start, TextUnit.Character, -Radius);
        int right = bounded.MoveEndpointByUnit(End, TextUnit.Character, Radius);
        if (left is > 0 or < -Radius || right is < 0 or > Radius || !live()) return null;
        if (bounded.CompareEndpoints(Start, line, Start) < 0)
            bounded.MoveEndpointByRange(Start, line, Start);
        if (bounded.CompareEndpoints(End, line, End) > 0)
            bounded.MoveEndpointByRange(End, line, End);
        if (!SafeRange(bounded) || !live()) return null;

        // A UIA character unit need not equal one UTF-16 unit. Verify both sides and the
        // selected offset exactly, even if the same word occurs more than once on this line.
        var prefix = bounded.Clone();
        prefix.MoveEndpointByRange(End, original, Start);
        var suffix = bounded.Clone();
        suffix.MoveEndpointByRange(Start, original, End);
        string before = prefix.GetText(Radius);
        if (!live()) return null;
        string after = suffix.GetText(Radius);
        if (!live()) return null;
        string actual = bounded.GetText(before.Length + selected.Length + after.Length);
        return Extract(before, selected, after, actual);
    }

    internal static string? Extract(string before, string selected, string after, string actual)
    {
        if (before.Length > Radius || after.Length > Radius || !IsShortPhrase(selected) ||
            !string.Equals(actual, before + selected + after, StringComparison.Ordinal)) return null;
        if (actual.Contains('@') || actual.Contains("://", StringComparison.Ordinal) ||
            actual.Contains("passcode", StringComparison.OrdinalIgnoreCase) ||
            actual.Contains("one-time code", StringComparison.OrdinalIgnoreCase) ||
            actual.Contains("verification code", StringComparison.OrdinalIgnoreCase) ||
            actual.Contains("security code", StringComparison.OrdinalIgnoreCase) ||
            System.Text.RegularExpressions.Regex.IsMatch(actual, @"\bOTP\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ||
            actual.Contains("password", StringComparison.OrdinalIgnoreCase) ||
            actual.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
            actual.Contains("bearer ", StringComparison.OrdinalIgnoreCase) ||
            actual.Contains("api_key", StringComparison.OrdinalIgnoreCase) ||
            actual.Contains("api key", StringComparison.OrdinalIgnoreCase) ||
            actual.Contains("access_token", StringComparison.OrdinalIgnoreCase) ||
            actual.Contains("access token", StringComparison.OrdinalIgnoreCase) ||
            actual.Contains("密码", StringComparison.Ordinal) || actual.Contains("验证码", StringComparison.Ordinal))
            return null;
        int start = before.Length, end = 0;
        while (start > 0 && !Boundaries.Contains(before[start - 1])) start--;
        while (end < after.Length && !Boundaries.Contains(after[end])) end++;
        string result = (before[start..] + selected + after[..end]).Trim();
        return result == selected.Trim() ? null : result;
    }
}
