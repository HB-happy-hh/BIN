using QuickTranslate;
using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Shell;

internal static partial class Program
{
    static void CheckSelectionWithSettings()
    {
        var key = new ApiKeyStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".test-key"));
        key.Save("sample-key-01");
        var api = new SampleApi();
        var saved = new TranslationPreferences(ModelNames.Flash);
        using var engines = new TranslationEngines(key, new DeepSeekClient(api), saved.Model);
        var home = new Home(engines) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false, ClosingApp = true };
        var chip = new Overlay { Opacity = 0 };
        var popup = new Overlay { Opacity = 0 };
        const string text = "The editor is inviting reviewers.";
        var line = new Rect(80, 80, 240, 22);
        var sample = new SelectionSnapshot(0, Environment.ProcessId, "sample", text, line, line, null, text);
        try
        {
            home.ApplyPreferences(saved);
            home.Show();
            foreach (bool editing in new[] { false, true })
            {
                var panel = new DeepSeekSettings(engines, null, saved)
                {
                    Owner = home, ShowActivated = false, Opacity = 0
                };
                panel.Show();
                if (editing)
                {
                    panel.SelectionOption.IsChecked = false;
                    Click(panel.ChangeKey);
                    panel.KeyEntry.Password = "unsaved-test-value";
                }
                int before = api.Visits;
                chip.Offer(sample, line.BottomRight, popup);
                Check(chip.IsChip && !popup.TryAccept(chip, sample with { Identity = "stale" }, home) &&
                    home.IsVisible && panel.IsVisible && !popup.IsVisible && api.Visits == before,
                    "a pending or stale selection must not disturb settings or request translation");
                Check(popup.TryAccept(chip, sample, home) && !home.IsVisible && !panel.IsVisible &&
                    popup.IsPinned && popup.Original.Text == text && !panel.Confirmed,
                    "a verified selection must open the floating view without committing settings");
                chip.Reset();
                var job = new SelectionTranslation(popup, new SelectionRange(sample, line.TopLeft, line.BottomRight));
                Until(() => _ = job.RunAsync(engines, saved, text, null), () => !job.Busy);
                Check(api.Visits == before + 1 && popup.CopyButton.IsEnabled && popup.Output.Text.Length > 0,
                    "translation must use the saved credentials once");
                job.MoveTo(home);
                home.Show();
                home.ResumeSettings();
                Check(home.HasResult && home.Entry.Text == text && panel.IsVisible == editing &&
                    home.OwnedWindows.Count == (editing ? 1 : 0), "only an unfinished settings draft should return");
                if (editing)
                {
                    using var draft = panel.KeyEntry.SecurePassword;
                    Check(!panel.SelectionEnabled && draft.Length == "unsaved-test-value".Length && !panel.Confirmed,
                        "returning to the editor must preserve unsaved settings and key input");
                    panel.CloseImmediately();
                }
            }
        }
        finally { popup.Close(); chip.Close(); home.Close(); key.Clear(); }
    }

    // Pause a real SSE reader between translated fragments, so the handover is deterministic.
    private sealed class SplitReply : MemoryStream
    {
        const string First = "data: {\"choices\":[{\"delta\":{\"content\":\"编辑正在\"}}]}\n\n";
        const string Last = "data: {\"choices\":[{\"delta\":{\"content\":\"邀请审稿人。\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n";
        readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public SplitReply(bool interrupted = false) : base(Encoding.UTF8.GetBytes(First + (interrupted ? "" : Last))) { }
        public void Resume() => release.TrySetResult();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position == 0) buffer = buffer[..Math.Min(buffer.Length, Encoding.UTF8.GetByteCount(First))];
            else await release.Task.WaitAsync(token).ConfigureAwait(false);
            return await base.ReadAsync(buffer, token).ConfigureAwait(false);
        }
    }

    static void CheckSelectionTransfer()
    {
        var key = new ApiKeyStore(Path.Combine(AppContext.BaseDirectory,Guid.NewGuid()+".test-key"));
        key.Save("sample-key-01");
        var api = new SampleApi();
        using var engines = new TranslationEngines(key, new DeepSeekClient(api), ModelNames.Flash);
        var home = new Home(engines);
        var options = new TranslationPreferences(ModelNames.Flash, ThinkingLevel.High);
        home.ApplyPreferences(options);
        const string text = "The editor is inviting reviewers.";
        const string full = "编辑正在邀请审稿人。";
        var source = new SelectionRange(new SelectionSnapshot(0,Environment.ProcessId,"sample",text,
            default,default,null,text),new Point(20,20),new Point(150,20));
        var popup = new Overlay();
        var active = new SelectionTranslation(popup);
        popup.HomeRequested += () => active.MoveTo(home);
        home.FloatingRequested += () => active = home.MoveTo(popup);
        Task run = Task.CompletedTask;
        void Start()
        {
            active = new SelectionTranslation(popup,source);
            popup.Chip.Visibility = Visibility.Collapsed;
            popup.Card.Visibility = Visibility.Visible;
            popup.Original.Text = text;
            popup.CopyButton.IsEnabled = false;
            run = active.RunAsync(engines,options,text,null);
        }
        try
        {
            var reply = new SplitReply();
            api.NextResponse = reply;
            Until(Start,()=>popup.Output.Text=="编辑正在");
            Click(popup.MaximizeButton);
            Check(home.Entry.Text==text && home.Result.Text=="编辑正在" && home.Message.Text=="" &&
                !home.HasResult && home.CopySourceButton.IsEnabled && !home.CopyResultButton.IsEnabled &&
                (string)home.TranslateButton.Content=="取消翻译" &&
                popup.Output.Text=="" && api.Visits==1,"transfer the partial result and current request");
            Until(reply.Resume,()=>run.IsCompleted);
            run.GetAwaiter().GetResult();
            Check(home.Result.Text==full && home.HasResult && home.CopyResultButton.IsEnabled && popup.Output.Text=="" &&
                api.Visits==1,"remaining chunks must only reach home, without a second request");
            Until(()=>Click(home.TranslateButton),()=>home.HasResult);
            Check(api.Visits==2 && home.Result.Text=="编辑目前正在邀请审稿人。","retry after expanding");
            Click(home.TranslateButton);
            Check(home.Result.Text==full && api.Visits==2,"lost existing replay history when expanding");

            Until(Start,()=>run.IsCompleted);
            run.GetAwaiter().GetResult();
            Click(popup.MaximizeButton);
            Check(home.Entry.Text==text && home.Result.Text=="编辑目前正在邀请审稿人。" &&
                home.HasResult && home.CopyResultButton.IsEnabled && api.Visits==3,"completed result transfer");

            var interrupted = new SplitReply(true);
            api.NextResponse=interrupted;
            Until(Start,()=>popup.Output.Text=="编辑正在");
            Click(popup.LogoButton);
            Until(interrupted.Resume,()=>run.IsCompleted);
            Check(!home.HasResult && !home.CopyResultButton.IsEnabled && home.Message.Text.Contains("未完成") &&
                Equals(home.TranslateButton.Content, "重试"),"error after expansion");
            var error = home.Message.Text;
            Click(home.FloatingButton);
            Check(!popup.CopyButton.IsEnabled && popup.RetryButton.Visibility==Visibility.Visible &&
                popup.Output.Text=="编辑正在" && popup.Message.Text==error, "returning an error should allow retry without duplicating its message");
            Click(popup.MaximizeButton);

            api.NextResponse = new SplitReply();
            Until(Start,()=>popup.Output.Text=="编辑正在");
            Click(popup.MaximizeButton);
            Until(()=>home.Entry.Text="Another sentence.",()=>run.IsCompleted);
            Check(home.Result.Text=="" && home.Message.Text=="" && !home.HasResult &&
                home.Entry.Text=="Another sentence." && !active.Busy,"editing must cancel the transferred request");

            api.Block=true;
            Until(Start,()=>api.Visits==6);
            const string waiting = "BIN 中 ( •̀ᴗ•́ )و";
            Save(popup,524,0,"waiting.png");
            Check(popup.Message.Text==waiting && popup.MiniMessage.Text==waiting,
                "floating and mini views should share the waiting message");
            Click(popup.MaximizeButton);
            Check(home.Message.Text==waiting && home.Result.Text=="","transfer before first token");
            Until(()=>Click(home.TranslateButton),()=>run.IsCompleted);
            Check(home.Message.Text.Contains("已取消") && Equals(home.TranslateButton.Content, "重试") &&
                !active.Busy && api.Visits==6,"cancel after expansion");

            // Both responses already exist before the window switch.
            api.Block = false;
            var original = new SplitReply();
            original.Resume();
            api.NextResponse = original;
            Until(Start,()=>run.IsCompleted);
            run.GetAwaiter().GetResult();
            void Retry()
            {
                popup.Output.Text="";
                popup.CopyButton.IsEnabled=false;
                run=active.RunAsync(engines,options,text,null);
            }
            Until(Retry,()=>run.IsCompleted);
            run.GetAwaiter().GetResult();
            Check(!active.NeedsTranslation && popup.Output.Text=="编辑目前正在邀请审稿人。","two cached results in the floating view");
            Until(Retry,()=>run.IsCompleted);
            Save(popup,524,0,"before-expand.png");
            Click(popup.MaximizeButton);
            Save(home,534,550,"expanded-home.png");
            Check(home.Result.Text==full && Equals(home.TranslateButton.Content, "重译") &&
                api.Visits==8,"expanded the wrong saved result");
            Click(home.TranslateButton);
            Check(home.Result.Text=="编辑目前正在邀请审稿人。" && api.Visits==8,"expansion discarded the second result");

            Check(AutomationProperties.GetName(home.FloatingButton)=="回到浮窗" &&
                WindowChrome.GetIsHitTestVisibleInChrome(home.FloatingButton) &&
                ToolTipService.GetInitialShowDelay(home.FloatingButton)==450 &&
                home.FloatingButton.ToolTip is ToolTip { Content: "回到浮窗" } &&
                home.FloatingButton.Content is Canvas, "missing icon-only title bar action or delayed hint");
            var cached = active;
            Click(home.FloatingButton);
            Check(active==cached && active.Source==source && !active.NeedsTranslation && !popup.IsMini && popup.CopyButton.IsEnabled &&
                popup.Original.Text==text && popup.Output.Text=="编辑目前正在邀请审稿人。" &&
                popup.AlternateButton.Visibility==Visibility.Visible && api.Visits==8, "return lost translated text or history");
            Until(Retry,()=>run.IsCompleted);
            Check(popup.Output.Text==full && api.Visits==8, "return from home triggered a paid replay");

            var fromSelection = new SplitReply();
            api.NextResponse = fromSelection;
            popup.Reset();
            Until(Start,()=>popup.Output.Text=="编辑正在");
            Click(popup.MaximizeButton);
            Click(home.FloatingButton);
            Until(fromSelection.Resume,()=>run.IsCompleted);
            Check(popup.Output.Text==full && popup.CopyButton.IsEnabled && home.Result.Text=="" &&
                api.Visits==9, "transferred stream did not return to the floating view");

            Click(popup.MaximizeButton);
            home.Entry.Text = "  Another sentence.  ";
            Click(home.FloatingButton);
            Check(!active.Submitted && active.Source==null && popup.Original.Text=="  Another sentence.  " &&
                popup.OriginalBox.Visibility==Visibility.Visible && !popup.CopyButton.IsEnabled &&
                popup.RetryButton.Visibility==Visibility.Visible && (string)popup.RetryButton.Content=="翻译" &&
                api.Visits==9,"a draft must stay local and preserve whitespace");
            Click(popup.MaximizeButton);
            Check(home.Entry.Text=="  Another sentence.  " && home.Message.Text=="" &&
                Equals(home.TranslateButton.Content, "翻译"),"returning a draft must not imply an error");
            var manual = new SplitReply();
            api.NextResponse = manual;
            Until(()=>Click(home.TranslateButton),()=>home.Result.Text=="编辑正在");
            Click(home.FloatingButton);
            Check(active.Busy && active.Source==null && popup.Output.Text=="编辑正在" &&
                !popup.CopyButton.IsEnabled && popup.RetryButton.Visibility==Visibility.Collapsed,
                "manual request did not transfer cleanly");
            Click(popup.MaximizeButton);
            Click(home.FloatingButton);
            Until(manual.Resume,()=>!active.Busy);
            Check(popup.Output.Text==full && popup.CopyButton.IsEnabled && home.Result.Text=="" &&
                api.Visits==10,"manual stream repeated or lost after multiple switches");

            Click(popup.MaximizeButton);
            home.Entry.Clear();
            Click(home.FloatingButton);
            Check(!active.Submitted && popup.Original.Text=="" && popup.Output.Text=="" &&
                popup.Message.Text.Contains("选中英文") && popup.RetryButton.Visibility==Visibility.Collapsed &&
                !popup.CopyButton.IsEnabled && api.Visits==10, "empty main window should return an idle card");
        }
        finally { active.Cancel(); home.ClosingApp=true; home.Close(); popup.Close(); key.Clear(); }
    }
}
