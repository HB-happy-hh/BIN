using System;

namespace QuickTranslate;

internal sealed record TranslationHistory(string Model, ThinkingLevel Thinking,
    TranslationPlan First, TranslationPlan? Alternative, bool ShowingAlternative);

// Scoped to one selection or one unchanged manual input. Only completed results
// are cached, never source context. Failed attempts don't advance the choice.
internal sealed class TranslationSession
{
    private TranslationPlan? first;
    private TranslationPlan? alternative;
    private bool showingAlternative;
    private (string Model, ThinkingLevel Thinking)? active;

    // First translation and first retry can use a fresh reference. Replaying a result never needs it.
    internal bool NeedsTranslation => alternative == null;
    internal bool NeedsTranslationFor(TranslationPreferences next) =>
        NeedsTranslation || active != (next.Model, next.Thinking);

    // Completed plans never contain the surrounding sentence or an in-flight request.
    internal TranslationHistory? CaptureReload() => first != null && active is { } engine
        ? new(engine.Model, engine.Thinking, first, alternative, showingAlternative) : null;

    internal void RestoreReload(TranslationHistory? history)
    {
        if (history == null) return;
        active = (history.Model, history.Thinking);
        first = history.First;
        alternative = history.Alternative;
        showingAlternative = alternative != null && history.ShowingAlternative;
    }

    internal TranslationPlan Next(string text, TranslationPreferences preferences, string? context = null)
    {
        // Opting out of new references must not charge for a replay or discard a completed result.
        // Read the current consent again when a new translation is actually needed.
        var engine = (preferences.Model, preferences.Thinking);
        if (active != engine)
        {
            first = alternative = null;
            showingAlternative = false;
            active = engine;
        }
        if (showingAlternative) return first!;
        if (alternative != null) return alternative;
        return new(Retry: first != null, Context: TranslationStrategy.Reference(text, preferences, context));
    }

    internal TranslationPlan Complete(TranslationPlan plan, string result)
    {
        string output = result.Trim();
        if (output.Length == 0) throw new InvalidOperationException("未收到完整译文，请重试。");
        var answer = plan with { Direct = output, Context = null };
        if (first == null)
        {
            first = answer;
            return first;
        }
        if (alternative == null)
        {
            if (string.Equals(first.Direct, output, StringComparison.Ordinal))
            {
                string detail = first.Detail.Length == 0 ? "重译结果相同" : first.Detail + " · 重译结果相同";
                alternative = first with { Detail = detail };
                first = alternative;
            }
            else alternative = answer;
        }
        showingAlternative = !showingAlternative;
        return showingAlternative ? alternative : first;
    }
}
