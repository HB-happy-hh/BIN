using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace QuickTranslate;

internal sealed record SelectionRange(SelectionSnapshot Snapshot, Point Start, Point End);
internal sealed record TranslationReload(bool Submitted, TranslationHistory? History);

// Both views share one history and request. Resolve the destination when a UI
// callback runs, since the window can change while the callback is queued.
internal sealed class SelectionTranslation
{
    private readonly TranslationSession session = new();
    private CancellationTokenSource? pending;
    private TranslationHistory? previousResult;
    private Overlay? overlay;
    private Overlay.ViewSizes? overlaySizes;
    private Home? home;
    internal SelectionRange? Source { get; }
    internal bool Submitted { get; private set; }
    internal bool Busy => pending != null;
    internal bool NeedsTranslation => session.NeedsTranslation;
    internal bool NeedsTranslationFor(TranslationPreferences next) => session.NeedsTranslationFor(next);

    internal SelectionTranslation(Overlay view, SelectionRange? source = null)
    {
        overlay = view;
        Source = source;
        Submitted = source != null;
    }

    internal SelectionTranslation(Home view) => home = view;

    internal SelectionTranslation(Home view, TranslationReload state) : this(view) => RestoreReload(state);

    internal TranslationReload CaptureReload() => new(Submitted, session.CaptureReload());

    internal void RestoreReload(TranslationReload state)
    {
        // The old UI Automation range belongs to the retired process. Do not re-read it.
        Submitted = state.Submitted;
        session.RestoreReload(state.History);
    }

    internal void MoveTo(Home destination)
    {
        if (overlay is not { } previous) return;
        // Reset releases the overlay for a new selection. Only this request should
        // recover both preferred sizes (including automatic height) on its return.
        previous.EndDrag();
        overlaySizes = previous.PreferredSizes;
        overlay = null;
        home = destination;
        destination.TakeSelection(previous, this);
    }

    internal void MoveTo(Overlay destination, Point? origin)
    {
        if (home is not { } previous) return;
        home = null;
        overlay = destination;
        if (overlaySizes is { } sizes) destination.PreferredSizes = sizes;
        destination.TakeHome(previous, this, origin);
    }

    internal void Cancel()
    {
        var work = pending;
        pending = null;
        work?.Cancel();
    }

    // Keep only complete, same-selection answers. A failed retranslation must
    // not replace a usable result with partial output or advance the replay cache.
    internal bool RestorePrevious(string message)
    {
        if (previousResult is not { } history) return false;
        previousResult = null;
        session.RestoreReload(history);
        var last = history.ShowingAlternative ? history.Alternative ?? history.First : history.First;
        if (home != null)
        {
            home.Finish(last);
            home.TranslateButton.Content = "重译";
            home.Message.Text = message;
        }
        else
        {
            overlay!.Finish(last);
            overlay.Status(message);
        }
        return true;
    }

    internal async Task RunAsync(TranslationEngines engines, TranslationPreferences options, string text,
        string? context, Func<CancellationToken, Task<string?>>? readContext = null)
    {
        if (Busy) return;
        previousResult = session.CaptureReload();
        Submitted = true;
        var dispatcher = home?.Dispatcher ?? overlay!.Dispatcher;
        using var work = new CancellationTokenSource();
        pending = work;
        var token = work.Token;
        bool previewing = true;
        void Post(Action update)
        {
            void Apply()
            {
                if (previewing && pending == work && !token.IsCancellationRequested) update();
            }
            if (dispatcher.CheckAccess()) Apply();
            else dispatcher.InvokeAsync(Apply);
        }
        try
        {
            if (readContext != null) context = await readContext(token);
            token.ThrowIfCancellationRequested();
            var plan = session.Next(text, options, context);
            context = null;
            // The SSE reader delivers the authoritative response. UI dispatcher
            // updates are only a preview; they may lag or move between views.
            var answer = new StringBuilder();
            await engines.TranslateAsync(options, plan, text,
                part =>
                {
                    answer.Append(part);
                    Post(() => { if (home == null) overlay!.Append(part); else home.Append(part); });
                },
                msg => Post(() => { if (home == null) overlay!.Status(msg); else home.Message.Text = msg; }), token);
            token.ThrowIfCancellationRequested();
            previewing = false; // No late preview may overwrite the completed response.
            var complete = session.Complete(plan, answer.ToString());
            previousResult = null;
            if (home == null) overlay!.Finish(complete);
            else home.Finish(complete);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (InvalidOperationException ex)
        {
            if (token.IsCancellationRequested) return;
            previewing = false;
            if (RestorePrevious(ex.Message)) return;
            if (home == null) overlay!.Error(ex.Message);
            else home.Error(ex.Message);
        }
        finally
        {
            if (pending == work)
            {
                pending = null;
                home?.EndRequest(this);
            }
        }
    }
}
