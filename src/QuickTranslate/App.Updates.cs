using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using Forms = System.Windows.Forms;

namespace QuickTranslate;

public partial class App
{
    private readonly Forms.ToolStripMenuItem updateItem = new("检查更新…");
    private ReleaseUpdater? releases;
    private Action? pendingExit;

    private void StartReleaseUpdates(string? cleanupToken)
    {
        var update = releases = new ReleaseUpdater(new ReleaseClient(), lifetime.Token, justUpdated: cleanupToken != null);
        update.Changed += () =>
        {
            if (!exiting) updateItem.Text = RenderUpdateStatus(home, update);
        };
        updateItem.Click += (_, _) => Dispatcher.InvokeAsync(OpenUpdateSettings);
        if (cleanupToken != null)
            _ = ReleaseInstaller.CleanupPreviousAsync(Environment.ProcessPath!, cleanupToken);
#if PORTABLE
        _ = CheckReleasesInBackground();
#endif
    }

    private async Task CheckReleasesInBackground()
    {
        var token = lifetime.Token;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(6), token);
            if (releases is { Phase: UpdatePhase.Idle } first) await first.CheckAsync();
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromHours(24), token);
                if (releases is { Busy: false } update) await update.CheckAsync();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    internal static string RenderUpdateStatus(Home editor, ReleaseUpdater update)
    {
        string label = update.Phase switch
        {
            UpdatePhase.Checking => "正在检查更新…",
            UpdatePhase.Available => $"更新至 {update.Available!.Version}",
            UpdatePhase.Downloading => $"下载中 {update.Progress * 100:0}%",
            UpdatePhase.Verifying => "正在校验",
            UpdatePhase.Waiting => "等待空闲",
            UpdatePhase.Installing => "正在更新",
            UpdatePhase.Failed when update.Available != null => "更新失败，重新尝试",
            _ => "检查更新…"
        };
        bool show = update.Available != null && update.Phase != UpdatePhase.Installed;
        editor.UpdateDot.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetItemStatus(editor.SettingsButton, show ? label : "");
        editor.SettingsButton.ToolTip = show ? $"设置 · {label}" : "设置";
        return label;
    }

    private void OpenUpdateSettings()
    {
        if (exiting || releases is not { } update) return;
        OpenSettings(null);
        // Never start a download from the tray or restart a running operation.
        if (update.Phase is UpdatePhase.Idle or UpdatePhase.Current ||
            (update.Phase == UpdatePhase.Failed && update.Available == null))
            _ = update.CheckAsync();
    }

    internal static void BindUpdates(DeepSeekSettings dialog, ReleaseUpdater update, Action install)
    {
        var row = dialog.Updates;
        void Refresh() => row.Render(update.Phase, update.Available?.Version, update.Progress, update.Error);
        row.CheckRequested += async () =>
        {
            // A retry applies only to the same file the user already approved.
            // A new version or changed digest needs its own explicit click.
            var retry = update.FailedInstall;
            await update.CheckAsync();
            if (retry != null && update.Phase == UpdatePhase.Available && update.Available == retry)
                install();
        };
        row.InstallRequested += install;
        row.CancelRequested += update.Cancel;
        update.Changed += Refresh;
        dialog.Closed += (_, _) => update.Changed -= Refresh;
        Refresh();
    }

    private async void ApplyRelease()
    {
        if (exiting || releases is not { Phase: UpdatePhase.Available, Busy: false } update) return;
#if PORTABLE
        // A local rebuild owns the executable while its own handoff is pending.
        bool Ready() => updateTimer?.IsEnabled != false && CanReload();
        if (await update.ApplyAsync(Environment.ProcessPath!, Ready, (build, receipt, token) =>
            ReleaseHandoff.SendAsync(build, CaptureDesktop, token, receipt)))
        {
            ExitApp();
            return;
        }
        if (pendingExit != null)
        {
            var exit = pendingExit;
            pendingExit = null;
            exit();
        }
#else
        await Task.CompletedTask;
        settings?.Updates.Render(UpdatePhase.Failed, null, 0, "请使用发布版 BIN.exe 进行更新。");
#endif
    }

    // A tray exit/restart may coincide with replacement. Let the installer finish
    // rollback and close the download before releasing the single-instance mutex.
    private bool DeferForUpdate(bool restart)
    {
        if (releases is not { Applying: true } update) return false;
        pendingExit = restart ? RestartApp : ExitApp;
        update.Cancel();
        return true;
    }
}
