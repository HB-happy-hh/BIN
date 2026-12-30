using System;
using System.Windows.Controls;

namespace QuickTranslate;

// Preserve selections independently in the main, floating and mini editors.
internal readonly record struct TranslationSelection(int Start, int Length)
{
    internal TranslationSelection(TextBox editor) : this(editor.SelectionStart, editor.SelectionLength) { }

    private void Restore(TextBox editor, int trimmed)
    {
        if (Length == 0) return;
        int first = Math.Max(0, Start - trimmed);
        int end = Math.Min(editor.Text.Length, Start + Length - trimmed);
        if (end > first && (editor.SelectionStart != first || editor.SelectionLength != end - first))
            editor.Select(first, end - first);
    }

    internal static void Append(TextBox editor, string delta)
    {
        var selection = new TranslationSelection(editor);
        editor.AppendText(delta);
        selection.Restore(editor, 0);
    }

    internal static void Finish(TextBox editor, string? complete)
    {
        string text = editor.Text;
        // Reconcile with the completed response even if a streaming UI update
        // is still queued. Preserve the user's selection when only adding a tail
        // or removing the initial whitespace.
        var result = complete ?? text.Trim();
        if (result == text) return;
        if (result.StartsWith(text, StringComparison.Ordinal))
        {
            Append(editor, result[text.Length..]);
            return;
        }
        var selection = new TranslationSelection(editor);
        editor.Text = result;
        selection.Restore(editor, text.Length - text.AsSpan().TrimStart().Length);
    }
}
