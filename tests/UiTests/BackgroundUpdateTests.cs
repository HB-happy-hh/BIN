using QuickTranslate;
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;

internal static partial class Program
{
    // Deliver one quarter, then one more quarter while settings is closed. The
    // remaining bytes never arrive, so this fixture cannot launch an installer.
    private sealed class PausedUpdate() : MemoryStream(new byte[4])
    {
        internal readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position == 1) await Resume.Task.WaitAsync(token).ConfigureAwait(false);
            if (Position >= 2) await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
            return await base.ReadAsync(buffer[..1], token).ConfigureAwait(false);
        }
    }

    private sealed class BackgroundReleases : HttpMessageHandler
    {
        private const string Asset = "https://github.com/HB-happy-hh/BIN/releases/download/v1.2.3/BIN-win-x64.exe";
        internal readonly PausedUpdate File = new();
        internal int Checks, Downloads;
        internal bool RejectDownload, ChangedAsset;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (request.RequestUri?.AbsoluteUri == Asset)
            {
                Downloads++;
                if (RejectDownload) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(File) });
            }
            if (request.RequestUri?.AbsoluteUri != "https://api.github.com/repos/HB-happy-hh/BIN/releases/latest")
                throw new InvalidOperationException("Unexpected release URL");
            Checks++;
            if (Checks == 1) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    tag_name = "v1.2.3", draft = false, prerelease = false,
                    assets = new[] { new { name = "BIN-win-x64.exe", state = "uploaded", size = 4,
                        digest = "sha256:" + new string(ChangedAsset ? '1' : '0', 64), browser_download_url = Asset } }
                })
            });
        }
    }

    static void CheckBackgroundUpdate()
    {
        var api = new BackgroundReleases();
        using var update = new ReleaseUpdater(new ReleaseClient(api), CancellationToken.None, new Version(1, 2, 2));
        var translation = new SampleApi();
        using var engines = new TranslationEngines(
            new ApiKeyStore(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid() + ".test-key")),
            new DeepSeekClient(translation));
        var home = new Home(engines) { ClosingApp = true };
        home.Entry.Text = "A draft that must not be sent.";
        home.Result.Text = "保留译文";
        string tray = App.RenderUpdateStatus(home, update);
        update.Changed += () => tray = App.RenderUpdateStatus(home, update);
        int installs = 0;
        Task<bool>? download = null;
        DeepSeekSettings Open()
        {
            var dialog = new DeepSeekSettings(engines, null);
            App.BindUpdates(dialog, update, () =>
            {
                installs++;
                download = update.ApplyAsync(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid() + ".test"),
                    () => false, (_, _, _) => throw new Exception("A partial update reached installation"));
            });
            return dialog;
        }
        var panel = Open();
        try
        {
            Until(() => Click(panel.Updates.ActionButton), () => update.Phase == UpdatePhase.Current);
            Check(panel.Updates.ActionButton.IsEnabled && home.UpdateDot.Visibility == Visibility.Collapsed &&
                tray == "检查更新…" && api.Downloads == 0, "the latest version should still allow manual checks");
            Until(() => Click(panel.Updates.ActionButton), () => update.Phase == UpdatePhase.Available);
            Check(api.Checks == 2 && api.Downloads == 0 && installs == 0 && tray == "更新至 1.2.3" &&
                home.UpdateDot.Visibility == Visibility.Visible && Equals(panel.Updates.ActionButton.Content, tray) &&
                AutomationProperties.GetItemStatus(home.SettingsButton) == tray, "checking must only mark the available release");
            Until(() => Click(panel.Updates.ActionButton), () => update.Progress == .25);
            var oldRow = panel.Updates;
            Check(oldRow.Meter.Value == .25 && oldRow.Status.Text == "25%" && panel.CanReload(new(), false),
                "download status must not make clean settings appear edited");
            panel.CloseImmediately();
            Until(() => api.File.Resume.TrySetResult(), () => update.Progress == .5);
            Check(oldRow.Meter.Value == .25 && update.Applying && tray == "下载中 50%" &&
                AutomationProperties.GetItemStatus(home.SettingsButton) == tray,
                "closing settings should detach the old row and leave the download running");
            panel = Open();
            Check(panel.Updates.Transfer.Visibility == Visibility.Visible && panel.Updates.Meter.Value == .5 &&
                panel.Updates.Status.Text == "50%" && panel.Updates.CancelButton.Visibility == Visibility.Visible &&
                api.Checks == 2 && api.Downloads == 1 && installs == 1, "reopening should resume the same progress without another request");
            panel.SelectionOption.IsChecked = false;
            Until(() => Click(panel.Updates.CancelButton), () => download?.IsCompleted == true);
            Check(!download!.GetAwaiter().GetResult() && !update.Busy && update.Phase == UpdatePhase.Available &&
                panel.Updates.ActionButton.IsEnabled && panel.Updates.ActionButton.Visibility == Visibility.Visible &&
                tray == "更新至 1.2.3" && api.Downloads == 1, "the reopened settings row must cancel and permit retry");
            Check(!panel.SelectionEnabled && !panel.Confirmed && !panel.CanReload(new(), false) &&
                home.Entry.Text == "A draft that must not be sent." && home.Result.Text == "保留译文" &&
                translation.Visits == 0, "update actions must not save settings, reset drafts or send translations");
            api.RejectDownload = true;
            Until(() => Click(panel.Updates.ActionButton), () => !update.Busy && update.Phase == UpdatePhase.Failed);
            Check(Equals(panel.Updates.ActionButton.Content, "重新尝试") && update.FailedInstall != null,
                "an interrupted download should offer a retry in the same row");
            Until(() => Click(panel.Updates.ActionButton), () => !update.Busy && api.Downloads == 3);
            Check(api.Checks == 3 && update.Phase == UpdatePhase.Failed && !panel.SelectionEnabled,
                "retry should recheck and download the same asset without saving settings");
            api.ChangedAsset = true;
            Until(() => Click(panel.Updates.ActionButton), () => update.Phase == UpdatePhase.Available);
            Check(api.Downloads == 3 && api.Checks == 4 && update.FailedInstall == null,
                "a different digest must require new approval");
        }
        finally { update.Cancel(); panel.CloseImmediately(); home.Close(); }
    }
}
