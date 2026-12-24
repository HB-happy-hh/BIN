using QuickTranslate;
using System;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

internal static partial class Program
{
    static void CheckWindowReload()
    {
        static T RoundTrip<T>(T state) where T : class
        {
            string json = JsonSerializer.Serialize(state);
            var copy = JsonSerializer.Deserialize<T>(json);
            Check(!json.Contains("sample-key-01") && Equals(copy, state), "unsafe or lossy window handoff");
            return copy!;
        }

        var key = new ApiKeyStore(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid() + ".test-key"));
        key.Save("sample-key-01");
        var api = new SampleApi();
        using var engines = new TranslationEngines(key, new DeepSeekClient(api), ModelNames.Flash);
        var options = new TranslationPreferences(ModelNames.Flash, ThinkingLevel.High);
        Home Editor()
        {
            var window = new Home(engines)
            {
                // CenterScreen follows the pointer across monitors. During Show,
                // WPF's initial DPI change can activate an otherwise hidden fixture.
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = SystemParameters.WorkArea.Left + 12, Top = SystemParameters.WorkArea.Top + 12,
                Opacity = 0, IsHitTestVisible = false, ShowActivated = false, ShowInTaskbar = false, ClosingApp = true
            };
            window.ApplyPreferences(options);
            return window;
        }
        var home = Editor();
        var resumed = Editor();
        var popup = new Overlay { Opacity = 0, IsHitTestVisible = false };
        var restored = new Overlay { Opacity = 0, IsHitTestVisible = false };
        try
        {
            const string text = "  The editor is inviting reviewers.  ";
            home.Entry.Text = text;
            home.Entry.Select(6, 6);
            var draft = RoundTrip(home.CaptureReload());
            home.Entry.Clear();
            home.RestoreReload(draft);
            Check(!home.IsVisible && home.Entry.Text == text && home.Entry.SelectedText == "editor" &&
                !home.HasResult && api.Visits == 0, "a hidden draft should remain local and hidden");

            home.Show();
            ((Grid)home.PaneDivider.Parent).RowDefinitions[1].Height = new GridLength(2, GridUnitType.Star);
            var split = new SplitReply();
            api.NextResponse = split;
            Until(() => Click(home.TranslateButton), () => home.Result.Text == "编辑正在");
            Check(home.ReloadBusy, "the update must wait for the active stream");
            Until(split.Resume, () => home.HasResult);
            string first = home.Result.Text;
            Until(() => Click(home.TranslateButton), () => home.HasResult);
            var state = RoundTrip(home.CaptureReload());
            Check(!home.ReloadBusy && state.Result != first && api.Visits == 2, "both translations should be cached");
            home.Hide();
            resumed.RestoreReload(state);
            Check(resumed.IsVisible && !resumed.IsActive && resumed.Entry.Text == text && resumed.Result.Text == state.Result &&
                resumed.CopyResultButton.IsEnabled && resumed.CaptureReload().SourceWeight == 2,
                "restored home lost its result, focus policy or divider");
            Click(resumed.TranslateButton);
            Check(resumed.Result.Text == first && api.Visits == 2, "a replay after updating must not issue a new request");

            var active = resumed.MoveTo(popup);
            Click(popup.OriginalButton);
            Click(popup.MiniButton);
            var card = RoundTrip(popup.CaptureReload());
            var job = RoundTrip(active.CaptureReload());
            popup.Hide();
            restored.RestoreReload(card with { Width = 390, Height = 240, MiniWidth = 225, MiniHeight = 95 });
            NextResizeFrame(restored);
            Check(restored.IsPinned && restored.IsMini && !restored.IsActive && restored.Original.Text == text &&
                restored.Output.Text == first && restored.MiniCopyButton.IsEnabled && restored.MiniCard.Width == 225 &&
                restored.MiniCard.Height == 95, "mini window did not retain its result and independent size");
            Click(restored.ExpandButton);
            Check(restored.Card.Width == 390 && restored.Card.Height == 240 && restored.OriginalBox.IsVisible &&
                restored.AlternateButton.IsVisible, "expanding after an update lost the full card state");
            var next = new SelectionTranslation(restored);
            next.RestoreReload(job);
            next.MoveTo(resumed);
            Click(resumed.TranslateButton);
            Check(resumed.Result.Text == state.Result && api.Visits == 2, "mini-to-home handoff lost the replay cache");
        }
        finally
        {
            home.Close();
            resumed.Close();
            popup.Close();
            restored.Close();
            key.Clear();
        }
    }
}
