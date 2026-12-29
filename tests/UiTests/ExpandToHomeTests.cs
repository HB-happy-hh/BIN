using QuickTranslate;
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

internal static partial class Program
{
    [DllImport("user32")]
    private static extern nint GetWindow(nint window, uint command);

    private static void CheckExpandToHome()
    {
        if (!Environment.UserInteractive || !SystemParameters.ClientAreaAnimation) return;
        var app = Application.Current;
        var invisible = new Style(typeof(Window));
        invisible.Setters.Add(new Setter(UIElement.OpacityProperty, 0d));
        app.Resources.Add(typeof(Window), invisible);
        using var engines = new TranslationEngines(new ApiKeyStore(Path.Combine(
            Path.GetTempPath(), Guid.NewGuid() + ".test-key")), new DeepSeekClient(new SampleApi()));
        var home = new Home(engines)
        {
            ShowActivated = false, ShowInTaskbar = false, Opacity = 0, IsHitTestVisible = false, ClosingApp = true
        };
        var popup = new Overlay { AnimateModeChanges = true, Opacity = 0, IsHitTestVisible = false };
        var other = new Window { ShowActivated = false, ShowInTaskbar = false, IsHitTestVisible = false };
        try
        {
            // Keep all test windows invisible and leave keyboard focus on the user's
            // desktop. A second ordinary HWND simulates an app covering the editor.
            other.Show();
            var blocker = new WindowInteropHelper(other).Handle;
            var editor = new WindowInteropHelper(home);
            bool AboveBlocker()
            {
                for (var next = GetWindow(editor.Handle, 2); next != 0; next = GetWindow(next, 2))
                    if (next == blocker) return true; // GW_HWNDNEXT
                return false;
            }
            const string source = "Keep the translation when expanding.";
            const string result = "放大时保留译文。";
            popup.Chip.Visibility = Visibility.Collapsed;
            popup.Card.Visibility = Visibility.Visible;
            popup.Original.Text = source;
            popup.Append(result);
            popup.Finish(new TranslationPlan());
            popup.Show();
            popup.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var current = new SelectionTranslation(popup);
            popup.HomeRequested += () => ModeTransition.Switch(popup, home, () =>
            {
                current.MoveTo(home);
                home.Show();
            });
            void Expand(bool timeout)
            {
                Click(popup.MaximizeButton);
                if (!ModeTransition.IsRunning)
                {
                    Check(home.IsVisible && !popup.IsVisible && AppCloaked(home) != true,
                        "direct expansion must leave the real editor visible");
                    return;
                }
                var layer = app.Windows.OfType<Window>().Single(w => w.Content is FoldTransition);
                Check(!home.Topmost && layer.Topmost && AppCloaked(home) != false,
                    "only the fold may stay topmost while expanding");
                Check(Desktop.SetWindowPos(blocker, 0, 0, 0, 0, 0, 0x0013) && !AboveBlocker(),
                    "the normal editor must start behind the other window");
                bool visibleAtClose = false;
                var foreground = Desktop.GetForegroundWindow();
                bool onTop = false, cloaked = false;
                layer.Closed += (_, _) =>
                {
                    onTop = AboveBlocker();
                    cloaked = AppCloaked(home) == true;
                    visibleAtClose = onTop && !cloaked;
                };
                if (timeout)
                {
                    // Expire the fallback timer before the first render tick.
                    System.Threading.Thread.Sleep(920);
                }
                Until(() => { }, () => !ModeTransition.IsRunning);
                Check(visibleAtClose && AboveBlocker() && home.IsVisible && !popup.IsVisible &&
                    (Desktop.GetStyle(editor.Handle, -20) & 8) == 0 && !home.Topmost,
                    $"expand timeout={timeout}, at close above={onTop}, cloaked={cloaked}, now above={AboveBlocker()}, visible={home.IsVisible}, popup={popup.IsVisible}, topmost={home.Topmost}, foreground changed={foreground!=Desktop.GetForegroundWindow()}");
                Check(home.Entry.Text == source && home.Result.Text == result && home.HasResult,
                    "expansion must preserve the source and translation");
            }
            Expand(false);
            current = home.MoveTo(popup);
            Click(popup.MiniButton);
            Until(() => { }, () => !ModeTransition.IsRunning);
            Click(popup.ExpandButton);
            Expand(true);

            // Outside input cancels the animation before the foreground window
            // necessarily changes. It must not raise BIN over the new click.
            current = home.MoveTo(popup);
            Click(popup.LogoButton);
            if (ModeTransition.IsRunning)
            {
                Check(Desktop.SetWindowPos(blocker, 0, 0, 0, 0, 0, 0x0013) && !AboveBlocker(),
                    "the second window must cover Home before cancellation");
                ModeTransition.Cancel();
                Check(!AboveBlocker() && home.IsVisible && AppCloaked(home) != true &&
                    home.Entry.Text == source && home.Result.Text == result,
                    "outside input should release the cloak without raising the editor over the new click");
            }
        }
        finally
        {
            ModeTransition.Cancel();
            popup.Close();
            home.Close();
            other.Close();
            app.Resources.Remove(typeof(Window));
        }
    }
}
