using QuickTranslate;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Threading;

internal static partial class Program
{
    // Deliver many one-character SSE events without any delay, then hold back the final event.
    private sealed class BurstReply : MemoryStream
    {
        internal static readonly string Prefix = string.Concat(Enumerable.Repeat("逐段显示译文，", 32));
        private static readonly string frames = string.Concat(Prefix.Select(c =>
            "data: {\"choices\":[{\"delta\":{\"content\":\"" + c + "\"}}]}\n\n"));
        private static readonly int pauseAt = Encoding.UTF8.GetByteCount(frames);
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal BurstReply() : base(Encoding.UTF8.GetBytes(frames +
            "data: {\"choices\":[{\"delta\":{\"content\":\"结束。\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n")) { }

        internal void Resume() => release.TrySetResult();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position < pauseAt) buffer = buffer[..Math.Min(buffer.Length, pauseAt - (int)Position)];
            else await release.Task.WaitAsync(token).ConfigureAwait(false);
            return await base.ReadAsync(buffer, token).ConfigureAwait(false);
        }
    }

    static void CheckStreamingBursts()
    {
        // A frame boundary must not split an emoji or an existing CRLF pair.
        string shown = "";
        using (var preview = new TranslationPreview(Dispatcher.CurrentDispatcher, default, part =>
        {
            Check(!char.IsHighSurrogate(part[^1]) && part[^1] != '\r' && part[0] != '\n',
                "streaming split a surrogate pair or line break");
            shown += part;
        }))
        {
            Until(() => preview.Receive("甲\ud83d"), () => shown.Length > 0);
            Until(() => preview.Receive("\ude80\r\n乙"), () => shown == "甲🚀\r\n乙");
            preview.Receive("中断前最后一段");
            preview.FlushPartial();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Check(shown == "甲🚀\r\n乙中断前最后一段", "an interruption should flush pending text exactly once");
        }

        var key = new ApiKeyStore(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid() + ".test-key"));
        key.Save("sample-key-01");
        var burst = new BurstReply();
        var api = new SampleApi { NextResponse = burst };
        using var engines = new TranslationEngines(key, new DeepSeekClient(api), ModelNames.Flash);
        var home = new Home(engines) { ClosingApp = true };
        var popup = new Overlay();
        try
        {
            home.ApplyPreferences(new TranslationPreferences(ModelNames.Flash));
            home.Entry.Text = "Show a long translation in order.";
            int changes = 0;
            void Count(object sender, TextChangedEventArgs e) => changes++;
            home.Result.TextChanged += Count;
            Until(() => Click(home.TranslateButton), () => home.Result.Text == BurstReply.Prefix);
            home.Result.TextChanged -= Count;
            Check(changes > 1 && changes < BurstReply.Prefix.Length && !home.CopyResultButton.IsEnabled,
                $"a burst should appear progressively in batches before completion, got {changes} changes");

            var job = home.MoveTo(popup);
            Click(popup.MiniButton);
            Until(burst.Resume, () => !job.Busy);
            Check(popup.Output.Text == BurstReply.Prefix + "结束。" && popup.MiniOutput.Text == popup.Output.Text &&
                popup.CopyButton.IsEnabled && api.Visits == 1, "the completed burst lost text after moving to mini");

            job.MoveTo(home);
            home.Entry.Text = "Cancel this translation while it is still streaming.";
            var canceled = new BurstReply();
            var next = new SplitReply();
            api.NextResponse = canceled;
            bool partial = false, leaked = false;
            const string replacement = "编辑正在邀请审稿人。";
            void ReplaceOnFirstPreview(object sender, TextChangedEventArgs e)
            {
                if (home.Result.Text.Length == 0) return;
                home.Result.TextChanged -= ReplaceOnFirstPreview;
                partial = home.Result.Text.Length < BurstReply.Prefix.Length;
                // Leave TextChanged before editing the input, without waiting for a timer or a frame.
                home.Dispatcher.InvokeAsync(() =>
                {
                    home.Entry.Text = "The editor is inviting reviewers.";
                    home.Result.TextChanged += (_, _) =>
                        leaked |= !replacement.StartsWith(home.Result.Text, StringComparison.Ordinal);
                    canceled.Resume();
                    api.NextResponse = next;
                    Click(home.TranslateButton);
                }, DispatcherPriority.Send);
            }
            home.Result.TextChanged += ReplaceOnFirstPreview;
            Until(() => Click(home.TranslateButton), () => home.Result.Text == "编辑正在");
            Until(next.Resume, () => home.HasResult);
            Check(partial && !leaked && home.Result.Text == replacement && api.Visits == 3,
                "a canceled burst must never append to a replacement translation");
        }
        finally { popup.Close(); home.Close(); key.Clear(); }
    }
}
