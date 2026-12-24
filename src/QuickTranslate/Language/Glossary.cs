using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace QuickTranslate;

internal sealed record TechTerm(string English, string Chinese, string Domain, bool Ambiguous, string? Expansion = null);

internal static partial class Glossary
{
    private sealed record Form(string Text, TechTerm Term, bool ExactCase);
    private readonly record struct Hit(int Start, int End, TechTerm Term);

    // Built once, then read concurrently. Full forms and plurals refer to the same record.
    private static readonly Dictionary<string, Form> Forms = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Form> ExactForms = new(StringComparer.Ordinal);
    private static readonly Dictionary<char, List<Form>> ByInitial = new();
    private static readonly char[] EdgeMarks = " \t\r\n'\"\u0060“”‘’「」『』?!,;:，。！？、；：…".ToCharArray();
    internal static int Count { get; }

    static Glossary()
    {
        Count = LoadCatalog();
    }

    private static void Index(TechTerm term, string name, bool exactCase)
    {
        var dictionary = exactCase ? ExactForms : Forms;
        if (dictionary.TryGetValue(name, out var earlier))
        {
            if (earlier.Term == term) return;
            throw new InvalidOperationException($"Duplicate glossary entry: {name}");
        }
        var form = new Form(name, term, exactCase);
        dictionary.Add(name, form);
        char initial = char.ToUpperInvariant(name[0]);
        if (!ByInitial.TryGetValue(initial, out var bucket))
            ByInitial.Add(initial, bucket = new List<Form>());
        bucket.Add(form);
    }

    internal static TechTerm? Lookup(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string key = Normalize(text);
        while (key.Length > 0)
        {
            // A period can start .NET, and a closing parenthesis can belong to O(n).
            if (ExactForms.TryGetValue(key, out var form) || Forms.TryGetValue(key, out form))
                return form.Term;
            string inner = key.Trim(EdgeMarks).TrimEnd('.');
            if (inner.Length >= 2 && (inner[0], inner[^1]) is
                ('(', ')') or ('（', '）') or ('[', ']') or ('【', '】') or ('{', '}'))
                inner = inner[1..^1];
            if (inner.Length == key.Length) return null;
            key = inner;
        }
        return null;
    }

    internal static IReadOnlyList<TechTerm> Match(string text, int limit = 6)
    {
        if (limit <= 0 || string.IsNullOrWhiteSpace(text)) return Array.Empty<TechTerm>();
        string source = Normalize(text);
        var hits = new List<Hit>();
        for (int i = 0; i < source.Length; i++)
        {
            if (i > 0 && InWord(source[i - 1])) continue;
            if (!ByInitial.TryGetValue(char.ToUpperInvariant(source[i]), out var forms)) continue;
            foreach (var form in forms)
            {
                int end = i + form.Text.Length;
                if (end > source.Length || (end < source.Length && InWord(source[end]))) continue;
                if (end < source.Length && form.Text[^1] is '+' or '#' && source[end] is '+' or '#') continue;
                var comparison = form.ExactCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                if (source.AsSpan(i, form.Text.Length).Equals(form.Text, comparison))
                    hits.Add(new Hit(i, end, form.Term));
            }
        }
        if (hits.Count == 0) return Array.Empty<TechTerm>();

        // Resolve overlaps before de-duplicating so that a repeated phrase cannot
        // leak a shorter nested term. Present the surviving hits in reading order.
        hits.Sort(static (x, y) =>
        {
            int length = (y.End - y.Start).CompareTo(x.End - x.Start);
            return length != 0 ? length : x.Start.CompareTo(y.Start);
        });
        var used = new bool[source.Length];
        var selected = new List<Hit>();
        foreach (var hit in hits)
        {
            var span = used.AsSpan(hit.Start, hit.End - hit.Start);
            if (span.Contains(true)) continue;
            span.Fill(true);
            selected.Add(hit);
        }
        selected.Sort(static (x, y) => x.Start.CompareTo(y.Start));
        var result = new List<TechTerm>(Math.Min(selected.Count, limit));
        var seen = new HashSet<TechTerm>();
        foreach (var hit in selected)
        {
            if (seen.Add(hit.Term)) result.Add(hit.Term);
            if (result.Count == limit) break;
        }
        return result;
    }

    private static bool InWord(char c)
    {
        // Chinese punctuation and adjacent Han characters often have no surrounding spaces.
        if (c is >= '\u3400' and <= '\u9fff') return false;
        return c == '_' || char.IsLetterOrDigit(c) || char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark;
    }

    private static string Normalize(string text)
    {
        var output = new StringBuilder(text.Length);
        bool space = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c))
            {
                space = output.Length > 0;
                continue;
            }
            if (space) output.Append(' ');
            space = false;
            // Typeset titles often use an en dash for paired adjectives. Keep
            // numeric ranges and negative signs intact.
            bool wordDash = c is '\u2013' or '\u2014' && i > 0 && i + 1 < text.Length &&
                            char.IsAsciiLetter(text[i - 1]) && char.IsAsciiLetter(text[i + 1]);
            output.Append(wordDash || c is '\u2010' or '\u2011' ? '-' : c);
        }
        return output.ToString();
    }
}
