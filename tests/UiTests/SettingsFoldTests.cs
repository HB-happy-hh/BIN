using QuickTranslate;
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

internal static partial class Program
{
    static void CheckSettingsFold()
    {
        if (!Environment.UserInteractive) return;
        var area = SystemParameters.WorkArea;
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".test-key");
        var keys = new ApiKeyStore(path);
        var api = new SampleApi();
        // The transition creates its own plain Window. Hide that surface before
        // Show too, without changing visibility, layout or the real render clock.
        var invisible = new Style(typeof(Window));
        invisible.Setters.Add(new Setter(UIElement.OpacityProperty, 0d));
        var app = Application.Current;
        app.Resources.Add(typeof(Window), invisible);
        try
        {
            keys.Save("sample-key-01");
            var saved = new TranslationPreferences(ModelNames.Pro, ThinkingLevel.Max);
            using var engines = new TranslationEngines(keys, new DeepSeekClient(api), saved.Model);
            var home = new Home(engines)
            {
                ShowActivated = false, ShowInTaskbar = false, Opacity = 0, IsHitTestVisible = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = area.Left + 12, Top = area.Top + 12,
                ClosingApp = true
            };
            try
            {
                home.ApplyPreferences(saved);
                home.Entry.Text = "Keep the draft during settings playback.";
                home.Show();
                home.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                CheckSettingsSaveOrder(home, engines, saved);
                int baseline = app.Windows.Count;
                DeepSeekSettings panel = null!;
                bool concealedAtShow = false;
                int closed = 0;
                home.SettingsRequested += _ =>
                {
                    concealedAtShow = false;
                    panel = new DeepSeekSettings(engines, null, saved)
                    {
                        Owner = home, Opacity = 0, ShowActivated = false, IsHitTestVisible = false
                    };
                    panel.IsVisibleChanged += (sender, _) =>
                    {
                        if (sender is DeepSeekSettings { IsVisible: true } visible)
                            concealedAtShow = AppCloaked(visible) != false;
                    };
                    panel.Closed += (_, _) => closed++;
                    ModeTransition.OpenSettings(panel);
                };
                bool HomeIntact() => home.IsVisible && home.IsEnabled && AppCloaked(home) != true &&
                    home.Entry.Text == "Keep the draft during settings playback." && api.Visits == 0;
                Window Layer() => app.Windows.OfType<Window>().Single(w => w.Content is FoldTransition);
                void Escape()
                {
                    var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(panel)!,
                        Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    panel.RaiseEvent(key);
                    Check(key.Handled, "the panel should consume Esc");
                }
                FoldTransition ClosePanel(Action close, bool confirm = false)
                {
                    int count = closed;
                    close();
                    Check(closed == count + 1 && !panel.IsVisible && panel.Confirmed == confirm &&
                        home.OwnedWindows.Count == 0 && HomeIntact(),
                        "settings must close and preserve confirmation semantics before the return animation ends");
                    Check(ModeTransition.IsRunning && app.Windows.Count == baseline + 1 &&
                        Layer() is { IsVisible: true, IsActive: false, IsHitTestVisible: false, Opacity: 0 },
                        "only the non-interactive folded panel may remain while closing");
                    return (FoldTransition)Layer().Content;
                }
                void WaitForClose()
                {
                    int count = closed;
                    Until(() => { }, () => !ModeTransition.IsRunning);
                    Check(closed == count && home.OwnedWindows.Count == 0 && app.Windows.Count == baseline &&
                        HomeIntact(), "return animation left a layer, closed twice or disturbed the editor");
                }
                Click(home.SettingsButton);
                Check(HomeIntact() && panel.IsVisible && !panel.Confirmed && panel.Draft == saved,
                    "opening settings must leave the live main window and current preferences intact");
                if (!ModeTransition.IsRunning)
                {
                    Check(!SystemParameters.ClientAreaAnimation || AppCloaked(panel) == null,
                        "an animation-capable desktop must exercise the actual settings fold");
                    Check(AppCloaked(panel) != true && app.Windows.Count == baseline + 1,
                        "fallback must reveal settings and leave no animation layer");
                    Click(panel.Done);
                    Check(!ModeTransition.IsRunning && !panel.IsVisible && app.Windows.Count == baseline &&
                        HomeIntact(), "direct closing should work without compositor support");
                    Console.WriteLine("Settings fold playback unavailable, checked direct opening and closing.");
                    return;
                }
                var layer = Layer();
                Check(concealedAtShow && AppCloaked(panel) != false && layer.IsVisible && layer.Opacity == 0 &&
                    !layer.IsHitTestVisible && !layer.IsActive, "conceal only the settings HWND before its first paint");
                ModeTransition.CancelFor(home);
                Check(ModeTransition.IsRunning && HomeIntact(), "the settings fold must not own the editor");
                var scene = (FoldTransition)layer.Content;
                var first = scene.CaptureFrame();
                scene.Progress = .45;
                var middle = scene.CaptureFrame();
                scene.Progress = 0;
                Check(first != null && middle != null && first.Bounds.Height < scene.TargetBounds.Height * .3 &&
                    middle.Bounds.Height > first.Bounds.Height && middle.Bounds.Height < scene.TargetBounds.Height,
                    "settings should unfold from a narrow strip without a full panel in the first frame");
                Until(() => home.Top += 8, () => !ModeTransition.IsRunning);
                Check(scene.HasLanded && (scene.TargetBounds.TopLeft - panel.PointToScreen(default)).Length <= 2 &&
                    panel.IsVisible && AppCloaked(panel) != true && !layer.IsVisible && app.Windows.Count == baseline + 1 &&
                    HomeIntact(), "the settings fold must finish at the live panel after the owner moves");
                panel.ContextOption.IsChecked = true;
                var closing = ClosePanel(() => Click(panel.SaveSettings), confirm: true);
                Check(panel.Draft.CloudContext && closing.Progress == 1, "save should start at the full panel with the new draft");
                var full = closing.CaptureFrame();
                closing.Progress = .45;
                var partial = closing.CaptureFrame();
                closing.Progress = 0;
                var strip = closing.CaptureFrame();
                closing.Progress = 1;
                Check(full != null && partial != null && strip != null &&
                    (full.Bounds.TopLeft - scene.TargetBounds.TopLeft).Length <= 2 &&
                    Math.Abs(full.Bounds.Height - scene.TargetBounds.Height) <= 2 &&
                    full.Bounds.Height > partial.Bounds.Height && partial.Bounds.Height > strip.Bounds.Height &&
                    strip.Bounds.Height < full.Bounds.Height * .3,
                    "the detached panel should fold down from its actual bounds into a thin strip");
                WaitForClose();
                Check(closing.Progress == 0, "the real return animation must finish folding before removing its layer");

                Click(home.SettingsButton);
                ModeTransition.CancelFor(panel);
                Click(panel.ChangeKey);
                panel.KeyEntry.Password = "pending-test-key";
                Escape();
                Check(panel.IsVisible && !ModeTransition.IsRunning && panel.KeyEntry.Password.Length == 0 &&
                    panel.KeyState.IsVisible && keys.Read() == "sample-key-01",
                    "Esc while editing must cancel only the key change");
                ClosePanel(Escape);
                WaitForClose();

                // Reverse twice without advancing the dispatcher. Neither direction
                // should briefly show a full-size panel or start at the opposite end.
                Click(home.SettingsButton);
                ((FoldTransition)Layer().Content).Progress = .6;
                var reverse = ClosePanel(() => Click(home.SettingsButton));
                Check(Math.Abs(reverse.Progress - .6) < .001, "the gear should reverse an in-flight opening in place");
                reverse.Progress = .35;
                Click(home.SettingsButton);
                var reopened = (FoldTransition)Layer().Content;
                Check(ModeTransition.IsRunning && Math.Abs(reopened.Progress - .35) < .001 &&
                    concealedAtShow && HomeIntact() && home.OwnedWindows.Count == 1 && app.Windows.Count == baseline + 2,
                    $"reopening during fold: active={ModeTransition.IsRunning}, progress={reopened.Progress}, " +
                    $"cloaked={concealedAtShow}, home={HomeIntact()}, owned={home.OwnedWindows.Count}, " +
                    $"windows={app.Windows.Count-baseline}, prior={reverse.TargetBounds}, target={reopened.TargetBounds}");
                Until(() => { }, () => !ModeTransition.IsRunning);
                Check(reopened.HasLanded && panel.IsVisible && AppCloaked(panel) != true &&
                    app.Windows.Count == baseline + 1, "the old return animation must not hide a reopened panel");
                ClosePanel(() => Click(panel.Done));
                WaitForClose();

                // Do not pump the dispatcher between clicks: closing and reopening
                // before the first render must retire precisely the previous layer.
                for (int i = 0; i < 3; i++)
                {
                    Click(home.SettingsButton);
                    Check(ModeTransition.IsRunning && panel.IsVisible && HomeIntact(), "repeat settings fold did not start");
                    if (i == 1) Click(panel.Done);
                    else Click(home.SettingsButton);
                    Check(!ModeTransition.IsRunning && !panel.IsVisible && home.OwnedWindows.Count == 0 &&
                        app.Windows.Count == baseline && HomeIntact(), "rapid settings toggle left a hidden panel or layer");
                }
                Click(home.SettingsButton);
                ModeTransition.CancelFor(panel);
                Check(panel.IsVisible && AppCloaked(panel) != true && app.Windows.Count == baseline + 1 &&
                    !ModeTransition.IsRunning && HomeIntact(), "cancellation must restore the live settings panel exactly once");
            }
            finally
            {
                ModeTransition.Cancel();
                home.Close();
            }
        }
        finally
        {
            app.Resources.Remove(typeof(Window));
            File.Delete(path);
        }
    }

    private static void CheckSettingsSaveOrder(Home home, TranslationEngines engines, TranslationPreferences saved)
    {
        static bool Above(nint a, nint b)
        {
            for (var next = GetWindow(a, 2); next != 0; next = GetWindow(next, 2))
                if (next == b) return true; // GW_HWNDNEXT
            return false;
        }
        // A normal window can be between the editor and the active panel.
        // IsVisible stays true even when that window covers the whole editor.
        var other = new Window { ShowActivated = false, ShowInTaskbar = false, IsHitTestVisible = false };
        var front = new Window { ShowActivated = false, ShowInTaskbar = false, IsHitTestVisible = false };
        try
        {
            other.Show();
            front.Show();
            var blocker = new WindowInteropHelper(other).Handle;
            var foreground = new WindowInteropHelper(front).Handle;
            var editor = new WindowInteropHelper(home).Handle;
            foreach (bool animate in new[] { true, false })
            {
                var dialog = new DeepSeekSettings(engines, null, saved)
                    { Owner = home, ShowActivated = false, IsHitTestVisible = false, Opacity = 0 };
                Until(() => ModeTransition.OpenSettings(dialog, animate), () => !ModeTransition.IsRunning);
                dialog.FoldOnClose = animate;
                var panel = new WindowInteropHelper(dialog).Handle;
                Check(Desktop.SetWindowPos(blocker, panel, 0, 0, 0, 0, 0x0013) &&
                    Desktop.SetWindowPos(foreground, 0, 0, 0, 0, 0, 0x0013) &&
                    Above(foreground, panel) && Above(panel, blocker) && Above(blocker, editor),
                    "expected settings between another app and a covered editor");
                dialog.ContextOption.IsChecked = true;
                Click(dialog.SaveSettings);
                Check(dialog.Confirmed && dialog.Draft.CloudContext && !dialog.IsVisible && Above(editor, blocker),
                    "saving must leave the editor in the panel's place in the window order");
                Until(() => { }, () => !ModeTransition.IsRunning);
                Check(Above(foreground, editor) && Above(editor, blocker) &&
                    !home.Topmost && (Desktop.GetStyle(editor, -20) & 8) == 0 &&
                    home.IsVisible && AppCloaked(home) != true && home.Entry.Text == "Keep the draft during settings playback.",
                    "finishing a save must preserve the visible editor, draft and normal window band");
            }
        }
        finally { other.Close(); front.Close(); }
    }
}
