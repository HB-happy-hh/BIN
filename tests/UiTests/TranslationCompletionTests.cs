using QuickTranslate;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

internal static partial class Program
{
    // Force the task's completion ahead of ordinary queued text appends. In real UI
    // use the dispatcher priority and current view must not determine the cached text.
    private sealed class EarlyCompletionContext(Dispatcher dispatcher) : SynchronizationContext
    {
        public TaskCompletionSource Posted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override void Post(SendOrPostCallback callback, object? state)
        {
            dispatcher.BeginInvoke(new Action(() => callback(state)), DispatcherPriority.Send);
            Posted.TrySetResult();
        }
    }

    static void CheckTranslationCompletion()
    {
        var key = new ApiKeyStore(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid() + ".test-key"));
        key.Save("sample-key-01");
        var api = new SampleApi();
        using var engines = new TranslationEngines(key, new DeepSeekClient(api), ModelNames.Flash);
        var options = new TranslationPreferences(ModelNames.Flash, ThinkingLevel.Off);
        const string prefix = "如果您使用了机器人常用的高级搜索词，或发送请求过快，有时就会";
        const string full = prefix + "看到此页面。";

        // UI Finish must reconcile the authoritative result rather than accept a
        // partial preview. Both floating modes mirror the same completed text.
        var directPopup = new Overlay();
        var directHome = new Home(engines);
        try
        {
            directPopup.Chip.Visibility = Visibility.Collapsed;
            directPopup.Card.Visibility = Visibility.Visible;
            directPopup.Append(prefix);
            Click(directPopup.MiniButton);
            directPopup.Finish(new TranslationPlan(Direct: full));
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Check(directPopup.Output.Text == full && directPopup.MiniOutput.Text == full &&
                directPopup.CopyButton.IsEnabled, "both floating previews must reconcile the authoritative answer");
            directHome.Append(prefix);
            directHome.Finish(new TranslationPlan(Direct: full));
            Check(directHome.Result.Text == full && directHome.HasResult,
                "main view completion must restore an unrendered suffix");
        }
        finally { directHome.ClosingApp = true; directHome.Close(); directPopup.Close(); }

        const string sample = "The editor is inviting reviewers.";
        const string samplePrefix = "编辑正在";
        const string sampleFull = samplePrefix + "邀请审稿人。";
        foreach (bool returnToFloating in new[] { false, true })
        {
            var popup = new Overlay();
            var home = new Home(engines);
            home.ApplyPreferences(options);
            var source = new SelectionRange(new SelectionSnapshot(0, Environment.ProcessId, "sample", sample,
                default, default, null, sample), new Point(20, 20), new Point(150, 20));
            var active = new SelectionTranslation(popup, source);
            var reply = new SplitReply();
            api.NextResponse = reply;
            int before = api.Visits;
            Task run = Task.CompletedTask;
            var completion = new EarlyCompletionContext(Dispatcher.CurrentDispatcher);
            try
            {
                Until(() =>
                {
                    popup.Chip.Visibility = Visibility.Collapsed;
                    popup.Card.Visibility = Visibility.Visible;
                    popup.Original.Text = sample;
                    popup.CopyButton.IsEnabled = false;
                    var previous = SynchronizationContext.Current;
                    SynchronizationContext.SetSynchronizationContext(completion);
                    try { run = active.RunAsync(engines, options, sample, null); }
                    finally { SynchronizationContext.SetSynchronizationContext(previous); }
                }, () => popup.Output.Text == samplePrefix);

                Click(popup.MiniButton);
                active.MoveTo(home);
                Check(home.Result.Text == samplePrefix && !home.HasResult && active.Busy,
                    "the streaming preview must survive a move from mini to main view");
                if (returnToFloating)
                {
                    Check(home.MoveTo(popup) == active, "moving back must retain the same request");
                    Click(popup.MiniButton);
                }

                Until(() =>
                {
                    // Keep the UI thread busy until the SSE reader has accepted the
                    // final fragment and queued completion. The tail has not rendered.
                    reply.Resume();
                    Check(completion.Posted.Task.Wait(TimeSpan.FromSeconds(3)),
                        "the completed stream must not wait on rendering");
                    Check((returnToFloating ? popup.Output.Text : home.Result.Text) == samplePrefix,
                        "the final stream fragment should still be pending in the dispatcher");
                }, () => run.IsCompleted);
                run.GetAwaiter().GetResult();
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                Check(api.Visits == before + 1 && !active.Busy &&
                    active.CaptureReload().History?.First.Direct == sampleFull,
                    "completion must cache all transport fragments, never the current preview");
                Check(returnToFloating
                    ? popup.Output.Text == sampleFull && popup.MiniOutput.Text == sampleFull && popup.CopyButton.IsEnabled
                    : home.Result.Text == sampleFull && home.HasResult && home.CopyResultButton.IsEnabled,
                    "completed view lost or duplicated text when completion outran the preview");
            }
            finally { active.Cancel(); home.ClosingApp = true; home.Close(); popup.Close(); }
        }
        key.Clear();
    }
}
