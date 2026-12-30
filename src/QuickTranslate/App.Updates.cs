using System;
using System.Threading.Tasks;
using System.Windows;
using Forms = System.Windows.Forms;

namespace QuickTranslate;

public partial class App
{
    private readonly Forms.ToolStripMenuItem updateItem = new("检查更新…");
    private ReleaseUpdater? releases;
    private UpdateWindow? updateWindow;
    private Action? pendingExit;

    private void StartReleaseUpdates(string? cleanupToken)
    {
        releases = new ReleaseUpdater(new ReleaseClient(), lifetime.Token);
        releases.Changed += RenderUpdate;
        updateItem.Click += (_, _) => Dispatcher.InvokeAsync(OpenUpdate);
        home.UpdateButton.Click += (_, _) => OpenUpdate();
        if (cleanupToken != null)
        {
            _ = ReleaseInstaller.CleanupPreviousAsync(Environment.ProcessPath!, cleanupToken);
            tray.ShowBalloonTip(4000, "BIN", $"已更新至 {ReleaseUpdater.Current}。", Forms.ToolTipIcon.Info);
        }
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
            while (!token.IsCancellationRequested)
            {
                if (releases is { Busy: false } updater && updateWindow == null)
                {
                    var previous = updater.Available?.Version;
                    await updater.CheckAsync();
                    if (!exiting && updateWindow == null && updater.Phase == UpdatePhase.Available &&
                        updater.Available is { } next && next.Version != previous)
                        tray.ShowBalloonTip(6000, $"BIN {next.Version} 可用",
                            "点击主窗口左上角的更新按钮，或右键托盘图标查看新版。", Forms.ToolTipIcon.Info);
                }
                await Task.Delay(TimeSpan.FromHours(24), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void RenderUpdate()
    {
        if (exiting || releases is not { } update) return;
        string? label = update.Phase switch
        {
            UpdatePhase.Available => $"更新至 {update.Available!.Version}",
            UpdatePhase.Downloading => $"下载中 {update.Progress:P0}",
            UpdatePhase.Verifying => "正在校验",
            UpdatePhase.Waiting => "等待更新",
            UpdatePhase.Installing => "正在更新",
            _ => null
        };
        updateItem.Text = label ?? (update.Phase == UpdatePhase.Checking ? "正在检查更新…" : "检查更新…");
        home.UpdateButton.Content = label;
        home.UpdateButton.Visibility = label == null ? Visibility.Collapsed : Visibility.Visible;
        updateWindow?.Render(update.Phase, update.Available, update.Progress, update.Error);
    }

    private void OpenUpdate()
    {
        if (exiting || releases is not { } update) return;
        if (updateWindow != null) { updateWindow.Activate(); return; }
        var window = updateWindow = new UpdateWindow { Topmost = overlay.IsVisible };
        window.Closed += (_, _) => updateWindow = null;
        window.CheckRequested += async () => await update.CheckAsync();
        window.InstallRequested += ApplyRelease;
        window.CancelRequested += update.Cancel;
        if (!update.Busy && update.Phase != UpdatePhase.Available) _ = update.CheckAsync();
        RenderUpdate();
        window.Show();
        window.Activate();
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
        else if (update.Phase == UpdatePhase.Failed && updateWindow == null)
            tray.ShowBalloonTip(5000, "BIN 更新未完成", update.Error ?? "请稍后重试。", Forms.ToolTipIcon.Warning);
#else
        await Task.CompletedTask;
        updateWindow?.Render(UpdatePhase.Failed, null, 0, "当前是开发构建，请使用发布版 BIN.exe 进行更新。");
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
