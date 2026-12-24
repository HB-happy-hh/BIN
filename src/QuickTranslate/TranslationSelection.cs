using System;
using System.Windows.Controls;

namespace QuickTranslate;

// Replacing a TextBox's text also resets the selection in any bound mirror.
internal readonly record struct TranslationSelection(int Start, int Length)
{
    internal TranslationSelection(TextBox editor) : this(editor.SelectionStart, editor.SelectionLength) { }

    private void Restore(TextBox editor, int trimmed)
    {
        if (Length == 0) return;
        int first = Math.Max(0, Start - trimmed);
        int end = Math.Min(editor.Text.Length, Start + Length - trimmed);
        if (end > first) editor.Select(first, end - first);
    }

    internal static void Update(TextBox editor, string text, TextBox? mirror = null, int trimmed = 0)
    {
        if (text == editor.Text) return;
        var selection = new TranslationSelection(editor);
        var mirrored = mirror == null ? default : new TranslationSelection(mirror);
        editor.Text = text;
        selection.Restore(editor, trimmed);
        if (mirror != null) mirrored.Restore(mirror, trimmed);
    }

    internal static void Finish(TextBox editor, string? complete, TextBox? mirror = null)
    {
        string text = editor.Text;
        // Reconcile with the completed response even if a streaming UI update
        // is still queued. Preserve the user's selection when only adding a tail
        // or removing the initial whitespace.
        Update(editor, complete ?? text.Trim(), mirror, text.Length - text.AsSpan().TrimStart().Length);
    }
}
