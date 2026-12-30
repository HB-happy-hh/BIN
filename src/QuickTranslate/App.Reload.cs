using System;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace QuickTranslate;

public partial class App
{
    private DispatcherTimer? updateTimer;
    private string? updateDirectory;
    private DateTime handledPublish;
    private long lastEditorChange;

    private static string? LocalTools()
    {
        if (LiveXaml.LocalRoot() is not { } root || !string.Equals(Environment.ProcessPath,
            Path.Combine(root, "dist", "BIN", "BIN.exe"), StringComparison.OrdinalIgnoreCase)) return null;
        return Path.Combine(root, ".tools");
    }

    private void StartLocalUpdates()
    {
        home.Entry.TextChanged += (_, _) => lastEditorChange = Environment.TickCount64;
        home.Entry.SelectionChanged += (_, _) => lastEditorChange = Environment.TickCount64;
        if (LocalTools() is not { } directory) return;
        updateDirectory = directory;
        // A receipt lets the build operator distinguish a running update from a staged one.
        try { File.WriteAllText(Path.Combine(directory, "bin-live.active"), ReleaseHandoff.BuildId); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        // A downloaded release can be newer than the last local build marker.
        var signal = Path.Combine(directory, "bin-live.release");
        if (File.GetLastWriteTimeUtc(signal) < File.GetLastWriteTimeUtc(Environment.ProcessPath!))
            handledPublish = File.GetLastWriteTimeUtc(signal);
        updateTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        updateTimer.Tick += CheckLocalUpdate;
        updateTimer.Start();
    }

    private void StopLocalUpdates()
    {
        updateTimer?.Stop();
        if (updateDirectory == null) return;
        try { File.Delete(Path.Combine(updateDirectory, "bin-live.active")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private bool CanReload() => !exiting && !confirming && pendingProbe == null && !ModeTransition.IsRunning &&
        !home.ReloadBusy && !input.SizingHome && current?.Busy != true && !overlay.IsDragging &&
        (current == null || overlay.IsPinned) && !overlay.AnyMenuOpen && !switchingEngine && !CodexConnectionDialog.IsOpen &&
        tray.ContextMenuStrip?.Visible != true && Mouse.Captured == null && Mouse.LeftButton == MouseButtonState.Released &&
        (settings == null || (settings.IsVisible && settings.CanReload(preferences, paused))) &&
        Environment.TickCount64 - lastEditorChange >= 1500;

    private DesktopReload? CaptureDesktop()
    {
        if (!CanReload()) return null;
        return new(home.CaptureReload(), current == null ? null : overlay.CaptureReload(), current?.CaptureReload(),
            settings == null ? null : new(settings.Width, settings.Height, settings.IsActive), paused);
    }

    private void RestoreDesktop(DesktopReload state)
    {
        home.RestoreReload(state.Home);
        if (state.Overlay != null && state.Current != null)
        {
            current = new SelectionTranslation(overlay);
            current.RestoreReload(state.Current);
            overlay.RestoreReload(state.Overlay);
            input.Watching = true;
        }
        else if (state.Settings != null) ShowSettings(null, state.Settings);
    }

    // Only a successful build publishes this small marker. Never build or run arbitrary
    // files on source saves, and never serialize the editor contents on an ordinary tick.
    private async void CheckLocalUpdate(object? sender, EventArgs e)
    {
        if (exiting || updateDirectory == null || updateTimer == null || releases?.Busy == true) return;
        var signal = new FileInfo(Path.Combine(updateDirectory, "bin-live.release"));
        if (!signal.Exists || signal.LastWriteTimeUtc == handledPublish) return;
        string build;
        try
        {
            if (signal.Length > 64 || !File.Exists(Path.Combine(updateDirectory, "bin-live.enabled"))) return;
            build = File.ReadAllText(signal.FullName).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        if (build == ReleaseHandoff.BuildId || !Guid.TryParseExact(build, "N", out _))
        {
            handledPublish = signal.LastWriteTimeUtc;
            return;
        }
        if (!CanReload()) return;
        updateTimer.Stop();
        try
        {
            DesktopReload? CaptureIfCurrent() =>
                File.GetLastWriteTimeUtc(signal.FullName) == signal.LastWriteTimeUtc &&
                File.Exists(Path.Combine(updateDirectory, "bin-live.enabled")) ? CaptureDesktop() : null;
            if (await ReleaseHandoff.SendAsync(build, CaptureIfCurrent, lifetime.Token))
            {
                ExitApp();
                return;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (exiting) return;
            handledPublish = signal.LastWriteTimeUtc;
            tray.ShowBalloonTip(4000, "BIN", "自动更新未完成，当前窗口和内容已保留。", System.Windows.Forms.ToolTipIcon.Warning);
        }
        if (!exiting) updateTimer.Start();
    }
}
