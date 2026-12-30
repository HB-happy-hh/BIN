using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace QuickTranslate;

public partial class App : Application
{
    private TranslationEngines engines = null!;
    private DeepSeekSettings? settings;
    private readonly CancellationTokenSource lifetime = new();
    private SelectionReader reader = null!;
    private InputMonitor input = null!;
    private Overlay overlay = null!;
    private Overlay chip = null!;
    private Home home = null!;
    private LiveXaml? live;
    private Forms.NotifyIcon tray = null!;
    private Forms.ToolStripMenuItem toggle = null!;
    private Drawing.Icon icon = null!;
    private Mutex? single;
    private EventWaitHandle? reopen;
    private RegisteredWaitHandle? listener;
    private bool paused, exiting, switchingEngine;
    private SelectionTranslation? current;
    private CancellationTokenSource? pendingProbe;
    private SelectionRange? candidate;
    private bool confirming;
    private long checkedAt;
    private CancellationTokenSource? verifying;
    private TranslationPreferences preferences = new();
    private long verifyChipUntil;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Contains("--self-test"))
        {
            int result = CheckInstallation();
            if (result == 0 && e.Args.Contains("--build-id")) Console.WriteLine(ReleaseHandoff.BuildId);
            Shutdown(result);
            return;
        }
        DesktopReload? resume = null;
        string? cleanupToken = null;
        if (e.Args.Contains("--release-update"))
        {
            cleanupToken = Environment.GetEnvironmentVariable(ReleaseHandoff.CleanupVariable);
            Environment.SetEnvironmentVariable(ReleaseHandoff.CleanupVariable, null);
            // Exercise the new binary and the incoming session before the old
            // process commits. An unavailable or incompatible child rolls back.
            if (string.IsNullOrEmpty(cleanupToken) ||
                (resume = ReleaseHandoff.Receive(state => CheckInstallation(state) == 0)) == null)
            {
                Shutdown(1);
                return;
            }
        }
        else if (e.Args.Contains("--live-reload"))
        {
            if (LocalTools() == null || (resume = ReleaseHandoff.Receive()) == null)
            {
                Shutdown(1);
                return;
            }
        }
        reopen = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\QuickTranslate.Hy7.Show");
        single = AcquireInstance(@"Local\QuickTranslate.Hy7.Desktop", resume != null || e.Args.Contains("--restart"));
        if (single == null) { reopen.Set(); Shutdown(); return; }
        if (e.Args.Contains("--check-chip") && Console.IsOutputRedirected)
            verifyChipUntil = Environment.TickCount64 + 120_000;
        listener = ThreadPool.RegisterWaitForSingleObject(reopen, (_, _) => Dispatcher.InvokeAsync(OpenHome), null, -1, false);
        reader = new SelectionReader();
        overlay = new Overlay { AnimateModeChanges = true };
        chip = new Overlay();
        chip.Translate += ConfirmOffer;
        preferences = TranslationPreferences.Load();
        engines = new(new ApiKeyStore(), new DeepSeekClient(), preferences.RememberedModel(false));
        if (!preferences.IsCodex && !engines.Configured) preferences = new();
        home = new Home(engines);
        home.FloatingRequested += OpenOverlay;
        home.SettingsRequested += OpenSettings;
        home.Closing += (_, _) => settings?.CloseImmediately();
        MainWindow = home;
        overlay.HomeRequested += OpenHome;
        overlay.Translate += Translate;
        overlay.Dismiss += Dismiss;
        overlay.CopyRequested += CopyTranslation;
        overlay.AlternateRequested += Translate;
        overlay.ModelRequested += SwitchOverlayModel;
        overlay.EngineRequested += SwitchOverlayEngine;
        overlay.SettingsRequested += OpenSettings;
        input = new InputMonitor();
        home.NativeSizingChanged += active => input.SizingHome = active;
        overlay.DragChanged += active =>
        {
            input.DraggingOverlay = active;
            // A read started before the overlay covered the original point is stale.
            verifying = null;
            checkedAt = Environment.TickCount64;
        };
        input.OverlayPointer += (pointer, released) =>
        {
            overlay.MoveDrag(pointer);
            if (released) overlay.EndDrag();
        };
        input.EscapePressed += () => { if (!CodexConnectionDialog.IsOpen && !overlay.CloseMenus()) Dismiss(); };
        input.OutsideInput += () => { ModeTransition.Cancel(); overlay.CloseMenus(); ClearOffer(); };
        input.Selected += Probe;
        input.Pulse += CheckSource;
        input.ForegroundChanged += hwnd =>
        {
            if (!Desktop.IsMine(hwnd)) overlay.CloseMenus();
            if (candidate is { } offer && offer.Snapshot.Window != hwnd) ClearOffer();
        };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开 BIN", null, (_, _) => OpenHome());
        menu.Items.Add("设置", null, (_, _) => OpenSettings(null));
        menu.Items.Add(updateItem);
        menu.Items.Add("创建桌面快捷方式", null, (_, _) => CreateDesktopShortcut());
        toggle = new Forms.ToolStripMenuItem("暂停划词", null, (_, _) => Toggle());
        menu.Items.Add(toggle);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("重启 BIN", null, (_, _) => RestartApp());
        menu.Items.Add("退出 BIN", null, (_, _) => ExitApp());
        icon = Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? Drawing.SystemIcons.Application;
        tray = new Forms.NotifyIcon { Text = "BIN · 英译中", Icon = icon, ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, a) => { if (a.Button == Forms.MouseButtons.Left) OpenHome(); };
        UpdateModels();
        live = LiveXaml.StartLocal(home, overlay, chip);
        bool startPaused = resume?.Paused ?? e.Args.Contains("--paused");
        if (startPaused || !input.Enable(true)) SetPaused(true);
        StartReleaseUpdates(cleanupToken);
        if (resume != null) RestoreDesktop(resume);
        else if (!e.Args.Contains("--tray") || (paused && !startPaused)) OpenHome();
        StartLocalUpdates();
        if (preferences.IsCodex) _ = RestoreCodexAsync();
        else if (engines.Configured) _ = RefreshModelsAsync();
        if (e.Args.Contains("--deepseek-settings"))
            Dispatcher.InvokeAsync(() => OpenSettings(null));
    }

    private void UpdateModels()
    {
        home.ApplyPreferences(preferences);
        var models = preferences.IsCodex ? engines.CodexModels : engines.Models;
        bool configured = preferences.IsCodex ? engines.CodexReady : engines.Configured;
        overlay.ApplyModels(preferences.Model, preferences.Thinking, models, configured, preferences.CloudContext);
        chip.ApplyModels(preferences.Model, preferences.Thinking, models, configured, preferences.CloudContext);
    }

    private async Task RestoreCodexAsync()
    {
        try
        {
            await engines.ConnectCodexAsync(lifetime.Token, interactive: false);
            if (exiting) return;
            var next = preferences.IsCodex && engines.CodexModels.Contains(preferences.Model)
                ? preferences.SelectModel(preferences.Model) : preferences;
            if (next != preferences) StorePreferences(next);
            else UpdateModels();
            settings?.ReloadModels();
        }
        catch (OperationCanceledException) { }
        catch (InvalidOperationException) { /* User-initiated refresh or translation can retry. */ }
    }

    private async Task RefreshModelsAsync()
    {
        try
        {
            await engines.RefreshAsync(null, lifetime.Token);
            if (exiting) return;
            if (preferences.IsCloud && !preferences.IsCodex && !engines.Models.Contains(preferences.Model))
            {
                UpdateModels();
                tray.ShowBalloonTip(4000, "BIN", "上次选择的 DeepSeek 模型已不可用，请重新选择。", Forms.ToolTipIcon.Info);
            }
            else UpdateModels();
            settings?.ReloadModels();
        }
        catch (OperationCanceledException) { }
        catch (InvalidOperationException) { /* Retain the chosen ID when temporarily offline. */ }
    }

    private void OpenSettings(string? requested)
    {
        if (exiting) return;
        if (!ModeTransition.IsClosingSettings) ModeTransition.Cancel();
        ShowHome();
        if (settings != null) { settings.Activate(); return; }
        ShowSettings(requested);
    }

    private void ShowSettings(string? requested, SettingsReload? restore = null)
    {
        var dialog = settings = new DeepSeekSettings(engines, requested, preferences, paused) { Owner = home };
        if (releases != null) BindUpdates(dialog, releases, ApplyRelease);
        if (restore != null)
        {
            dialog.Width = restore.Width;
            dialog.Height = restore.Height;
            dialog.ShowActivated = restore.Active;
        }
        live?.Attach(dialog);
        dialog.CredentialChanged += () =>
        {
            if (!preferences.IsCodex) home.ResetTranslation();
            ChangePreferences(preferences.WithoutDeepSeekContext());
        };
        dialog.Closed += (_, _) => SettingsClosed(dialog);
        ModeTransition.OpenSettings(dialog, animate: restore == null);
    }

    private void SettingsClosed(DeepSeekSettings dialog)
    {
        settings = null;
        if (exiting) return;
        var next = preferences;
        if (dialog.Confirmed) next = dialog.Draft;
        if (dialog.Confirmed && dialog.SelectionEnabled == paused) SetPaused(!dialog.SelectionEnabled);
        if (next == preferences) UpdateModels();
        else ChangePreferences(next);
    }

    private void ChangePreferences(TranslationPreferences value)
    {
        if (exiting || value == preferences) return;
        ClearOffer();
        StorePreferences(value);
    }

    private void StorePreferences(TranslationPreferences value)
    {
        preferences = value;
        UpdateModels();
        if (!preferences.Save())
            tray.ShowBalloonTip(3000, "BIN", "当前窗口的设置已更新，未能保存到本机。", Forms.ToolTipIcon.Warning);
    }

    private async void SwitchOverlayEngine(bool codex)
    {
        if (switchingEngine || current is not { } job || paused || exiting) return;
        switchingEngine = true;
        var before = preferences;
        try
        {
            if (codex)
            {
                if (!before.CodexApproved && !engines.CodexReady &&
                    !CodexConnectionDialog.Confirm(overlay)) return;
                if (!engines.CodexReady) await engines.ConnectCodexAsync(lifetime.Token);
            }
            else
            {
                if (!engines.Configured) { OpenSettings("deepseek"); return; }
                if (engines.Models.Length == 0 || before.IsCodex)
                    await engines.RefreshAsync(null, lifetime.Token);
            }
            if (exiting || paused || current != job || preferences != before) return;
            var choices = codex ? engines.CodexModels : engines.Models;
            string model = before.RememberedModel(codex);
            if (model.Length == 0) model = codex ? engines.CodexDefault : choices.FirstOrDefault() ?? "";
            if (!choices.Contains(model)) { OpenSettings(codex ? "codex" : "deepseek"); return; }
            ApplyOverlayChoice(job, before.SelectModel(model));
        }
        catch (OperationCanceledException) { }
        catch (InvalidOperationException ex)
        {
            if (!exiting && current == job)
                MessageBox.Show(overlay, ex.Message, "BIN", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally { switchingEngine = false; }
    }

    private void SwitchOverlayModel(string model, ThinkingLevel thinking)
    {
        if (switchingEngine || current is not { } job || paused || exiting) return;
        if (preferences.IsCodex
            ? !engines.CodexReady || !engines.CodexModels.Contains(model)
            : !engines.Configured || !engines.Models.Contains(model))
        { OpenSettings(null); return; }
        if (model == preferences.Model && thinking == preferences.Thinking) return;
        var next = model == preferences.Model
            ? preferences.WithThinking(thinking) : preferences.SelectModel(model);
        ApplyOverlayChoice(job, next);
    }

    private void ApplyOverlayChoice(SelectionTranslation job, TranslationPreferences next)
    {
        if (next == preferences) { UpdateModels(); return; }
        if (job.Busy)
        {
            job.Cancel();
            if (!job.RestorePrevious("")) overlay.Error("翻译已取消。");
        }
        ChangePreferences(next);
    }

    // Check packaged resources and request state without desktop hooks, credentials or network calls.
    private static int CheckInstallation(DesktopReload? incoming = null)
    {
        // Construct all three packaged views before a build is allowed to replace a working BIN.
        var isolated = System.IO.Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N") + ".test-key");
        using var service = new TranslationEngines(new ApiKeyStore(isolated), new DeepSeekClient());
        var editor = new Home(service) { ClosingApp = true };
        var panel = new DeepSeekSettings(service, null);
        var view = new Overlay();
        try
        {
            var size = (double)editor.FindResource("TranslationFontSize");
            // WPF's legacy overlay paints over the glyphs and ignores SelectionTextBrush.
            foreach (var text in new[] { editor.Entry, editor.Result, view.Original, view.Output, view.MiniOutput, view.MiniOriginal })
                if (text.SelectionOpacity != 1 || text.SelectionBrush != view.FindResource("TextSelection") ||
                    text.SelectionTextBrush != view.FindResource("Ink")) return 9;
            if (editor.Result.FontSize != size || view.Output.FontSize != size || view.MiniOutput.FontSize != size ||
                editor.Result.Style != view.Output.Style || view.MiniOutput.Style != view.Output.Style) return 8;
            if (view.ModelOptions.Children.Count != 0) return 1;
            view.ApplyModels(ModelNames.Flash, ThinkingLevel.Off, [ModelNames.Flash], true);
            if (view.ModelOptions.Children.Count != 1 || view.LevelOptions.Children.Count != 4) return 2;
            var options = new TranslationPreferences(ModelNames.Flash);
            var check = new TranslationSession();
            var plan = check.Next("bank", options, "the river bank");
            if (plan.Context != null || plan.Retry || plan.Direct != null) return 3;
            check.Complete(plan, "银行");
            var retry = check.Next("bank", options);
            if (!retry.Retry) return 4;
            check.Complete(retry, "河岸");
            var resumed = new TranslationSession();
            resumed.RestoreReload(check.CaptureReload());
            if (resumed.Next("bank", options).Direct != "银行") return 5;
            if (!panel.CanReload(new(), false) || editor.ReloadBusy) return 6;
            panel.Updates.Render(UpdatePhase.Downloading, null, .42, null);
            if (panel.Updates.Meter.Value != .42 || !panel.CanReload(new(), false)) return 11;
            editor.Entry.Text = "draft";
            var snapshot = editor.CaptureReload();
            editor.Entry.Clear();
            editor.RestoreReload(snapshot);
            if (editor.Entry.Text != "draft" || editor.HasResult) return 7;
            if (incoming != null)
            {
                editor.RestoreReload(incoming.Home with { Visible = false });
                if (incoming.Overlay is { } card) view.RestoreReload(card, show: false);
                if (incoming.Settings is { } setup) { panel.Width = setup.Width; panel.Height = setup.Height; }
                if (editor.Entry.Text != incoming.Home.Source || editor.Result.Text != incoming.Home.Result ||
                    (incoming.Overlay is { } saved && view.Output.Text != saved.Output)) return 10;
            }
            return 0;
        }
        finally { view.Close(); panel.Close(); editor.Close(); }
    }

    private void OpenHome()
    {
        if (exiting) return;
        if (current != null && overlay.IsPinned)
        {
            ModeTransition.Switch(overlay, home, ShowHome);
            return;
        }
        ModeTransition.Cancel();
        ShowHome();
    }

    private void ShowHome()
    {
        ClearOffer();
        if (current is { } active)
        {
            // Transfer ownership before showing Home. Dismiss would cancel the stream.
            current = null;
            input.Watching = false;
            active.MoveTo(home);
        }
        if (!home.IsVisible)
        {
            // A background update can restore Home without activating it. This
            // explicit request should focus it again when its animation ends.
            home.ShowActivated = true;
            home.Show();
        }
        if (home.WindowState == WindowState.Minimized) home.WindowState = WindowState.Normal;
        // An animated expansion presents the editor only after DWM uncloaks it.
        if (!ModeTransition.IsOpeningHome)
        {
            home.ResumeSettings();
            home.PresentEditor(activate: true);
        }
    }

    private void OpenOverlay()
    {
        if (exiting || !home.IsVisible || current != null) return;
        settings?.CloseImmediately();
        ClearOffer();
        ModeTransition.Switch(home, overlay, () =>
        {
            current = home.MoveTo(overlay);
            input.Watching = true;
        });
    }

    internal static string Copy(string text)
    {
        try { Clipboard.SetText(text); return "已复制"; }
        catch (System.Runtime.InteropServices.COMException) { return "复制失败，重试"; }
    }

    // A new range only owns its icon and verification. It cannot cancel the translation.
    private void ClearOffer()
    {
        var probe = pendingProbe;
        if (probe == null) return;
        pendingProbe = verifying = null;
        candidate = null;
        confirming = false;
        probe.Cancel();
        probe.Dispose();
        chip.Reset();
        input.Watching = current != null;
    }

    private void ReplaceTranslation(SelectionTranslation? next)
    {
        var old = current;
        current = next;
        input.Watching = next != null || candidate != null;
        old?.Cancel();
    }

    private void Dismiss()
    {
        ClearOffer();
        if (current == null) return;
        ModeTransition.CancelFor(overlay);
        SelectionTrace.Mark("Dismiss");
        ReplaceTranslation(null);
        overlay.Reset();
    }

    private async void Probe(nint window, Point start, Point point)
    {
        // Settings is modeless. Only the saved pause state controls external
        // selections. InputMonitor already excludes BIN's own windows.
        if (paused || exiting || switchingEngine || CodexConnectionDialog.IsOpen) return;
        SelectionTrace.Mark("ReadSelection");
        ClearOffer();
        var probe = pendingProbe = new CancellationTokenSource();
        var token = probe.Token;
        try
        {
            await Task.Delay(45, token);
            var read = await reader.ReadAsync(window, point, token, start);
            if (pendingProbe != probe) return;
            if (read == null || Desktop.GetForegroundWindow() != window) { ClearOffer(); return; }
            candidate = new(read, start, point);
            checkedAt = Environment.TickCount64;
            input.Watching = true;
            chip.Offer(read, point, overlay);
            SelectionTrace.Mark(chip.IsChip ? "ChipShown" : "ChipMissing");
            if (Environment.TickCount64 < verifyChipUntil)
            {
                // One opt-in smoke check after rendering and the first selection
                // recheck. Do not report pointer coordinates or document contents.
                await Task.Delay(760, token);
                if (pendingProbe == probe && chip.IsChip)
                {
                    verifyChipUntil = 0;
                    Console.WriteLine(chip.ChipCanReceiveClick() ? "CHIP_HIT_OK" : "CHIP_OBSCURED");
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async void CheckSource()
    {
        if (confirming || pendingProbe is not { } job || candidate is not { } offer) return;
        var saved = offer.Snapshot;
        if (Desktop.GetForegroundWindow() != saved.Window) { ClearOffer(); return; }
        if (overlay.IsDragging || verifying == job || Environment.TickCount64 - checkedAt < 450) return;
        verifying = job;
        checkedAt = Environment.TickCount64;
        try
        {
            var next = await reader.ReadAsync(saved.Window, offer.End, job.Token, offer.Start, newGesture: false);
            if (pendingProbe != job || verifying != job) return;
            if (next == null || !SelectionReader.Same(saved, next))
            {
                SelectionTrace.Mark(next == null ? "LostRange" : "RangeChanged");
                ClearOffer();
            }
        }
        catch (OperationCanceledException) { }
        finally { if (verifying == job) verifying = null; }
    }
    private async void ConfirmOffer()
    {
        if (confirming || pendingProbe is not { } probe || candidate is not { } offer) return;
        confirming = true;
        verifying = null;
        var saved = offer.Snapshot;
        string text = saved.RawText;
        bool withContext = saved.Warning == null && TranslationStrategy.ShouldReadContext(preferences, text);
        var verified = withContext
            ? await reader.ReadWithContextAsync(saved.Window, offer.End, probe.Token, offer.Start)
            : await reader.ReadAsync(saved.Window, offer.End, probe.Token, offer.Start, newGesture: false);
        if (pendingProbe != probe) return;
        bool accepted = Desktop.GetForegroundWindow() == saved.Window && overlay.TryAccept(chip, verified, home);
        ClearOffer();
        if (!accepted) return;
        ReplaceTranslation(new SelectionTranslation(overlay, offer));
        RunTranslation(first: true, verified?.Context);
    }

    private void CopyTranslation()
    {
        if (!overlay.IsPinned) return;
        if (overlay.IsMiniOriginal) overlay.CopyFeedback(Copy(overlay.Original.Text));
        else if (current is { Busy: false } && overlay.CopyButton.IsEnabled)
            overlay.CopyFeedback(Copy(overlay.Output.Text));
    }

    private void Translate() => RunTranslation(first: false, null);

    private async void RunTranslation(bool first, string? context)
    {
        if (current is not { Busy: false } job || paused || exiting) return;
        var active = job.Source;
        var saved = active?.Snapshot;
        string original = saved?.RawText ?? overlay.Original.Text;
        string text = saved == null ? original.Trim() : original;
        if (!first) overlay.Begin(original);
        var warning = saved == null ? Home.InputWarning(original) : saved.Warning;
        if (warning != null) { overlay.Error(warning, false); return; }
        if (!engines.CanTranslate(preferences))
        {
            overlay.Error("请点击上方「模型」，选择翻译引擎和模型。");
            return;
        }
        // A retry must not borrow a new selection's context or override a later opt-out.
        bool reread = !first && pendingProbe == null && job.NeedsTranslationFor(preferences) &&
            saved != null && TranslationStrategy.ShouldReadContext(preferences, text) && Desktop.GetForegroundWindow() == saved.Window;
        async Task<string?> ReadAgain(CancellationToken token)
        {
            if (active == null) return null;
            var again = await reader.ReadWithContextAsync(active.Snapshot.Window, active.End, token, active.Start);
            return preferences.CloudContext && again != null && SelectionReader.Same(active.Snapshot, again) ? again.Context : null;
        }
        await job.RunAsync(engines, preferences, text, context, reread ? ReadAgain : null);
    }

    private void SetPaused(bool value)
    {
        paused = value; Dismiss();
        if (!input.Enable(!paused)) paused = true;
        toggle.Text = paused ? "恢复划词" : "暂停划词";
        tray.Text = paused ? "BIN · 已暂停" : "BIN · 英译中";
        home.UpdateState(paused);
        if (settings != null) settings.SelectionOption.IsChecked = !paused;
    }
    private void Toggle()
    {
        if (!exiting) SetPaused(!paused);
    }

    // Only a replacement process waits for shutdown. A normal second launch opens the existing window.
    internal static Mutex? AcquireInstance(string name, bool restarting)
    {
        var mutex = new Mutex(false, name);
        try
        {
            if (mutex.WaitOne(restarting ? 10_000 : 0)) return mutex;
        }
        catch (AbandonedMutexException) { return mutex; } // The previous owner crashed. We now own the mutex.
        mutex.Dispose();
        return null;
    }

    private void RestartApp()
    {
        if (exiting || DeferForUpdate(restart: true)) return;
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            if (string.Equals(System.IO.Path.GetFileName(start.FileName), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
            start.ArgumentList.Add("--restart");
            if (!home.IsVisible || home.WindowState == WindowState.Minimized) start.ArgumentList.Add("--tray");
            if (paused) start.ArgumentList.Add("--paused");
            using var replacement = Process.Start(start) ?? throw new InvalidOperationException();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            tray.ShowBalloonTip(4000, "BIN", "重启失败，BIN 仍在运行。请检查程序路径后重试。", Forms.ToolTipIcon.Warning);
            return;
        }
        ExitApp();
    }

    private void ExitApp()
    {
        if (exiting || DeferForUpdate(restart: false)) return;
        exiting = true;
        ModeTransition.Cancel();
        StopLocalUpdates();
        live?.Dispose();
        lifetime.Cancel();
        releases?.Dispose();
        settings?.CloseImmediately();
        listener?.Unregister(null);
        Dismiss();
        input.Dispose();
        reader.Dispose();
        tray.Visible = false;
        tray.ContextMenuStrip?.Dispose();
        tray.Dispose(); icon.Dispose();
        home.ClosingApp = true;
        home.Close(); chip.Close(); overlay.Close();
        engines.Dispose();
        Shutdown();
    }
    protected override void OnExit(ExitEventArgs e)
    {
        reopen?.Dispose();
        single?.ReleaseMutex();
        single?.Dispose();
        lifetime.Dispose();
        base.OnExit(e);
    }
}
