using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace QuickTranslate;

public partial class Home : Window
{
    private readonly TranslationEngines engines;
    private readonly DispatcherTimer copyTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private Button? copyFeedback;
    private SelectionTranslation? translation;
    private Point? floatingOrigin;
    private bool paused;
    private TranslationPreferences preferences = new();
    internal event Action? FloatingRequested;
    internal bool HasResult
    {
        get;
        private set
        {
            field = value;
            CopyResultButton.IsEnabled = value;
            if (!value && copyFeedback == CopyResultButton) ResetCopy();
        }
    }
    internal event Action<string?>? SettingsRequested;
    public bool ClosingApp { get; set; }
    internal Home(TranslationEngines service, Func<string, string>? copy = null)
    {
        engines = service;
        InitializeComponent();
        InitializeCaption();
        copy ??= App.Copy;
        copyTimer.Tick += (_, _) => ResetCopy();
        CopySourceButton.Click += (_, _) => CopyText(CopySourceButton, Entry.Text, copy);
        CopyResultButton.Click += (_, _) => CopyText(CopyResultButton, Result.Text, copy);
        FloatingButton.Click += (_, _) => FloatingRequested?.Invoke();
        SettingsButton.Click += (_, _) =>
        {
            // Only the gear toggles. A translation that needs setup must still open settings.
            var panel = OwnedWindows.OfType<DeepSeekSettings>().FirstOrDefault();
            if (panel != null) panel.Close();
            else SettingsRequested?.Invoke(null);
        };
        IsVisibleChanged += (_, _) => { if (!IsVisible) ModeTransition.CancelFor(this); };
        Closing += (_, e) =>
        {
            ResetCopy();
            Cancel();
            if (!ClosingApp)
            {
                e.Cancel = true;
                Hide(); Entry.Clear(); ClearResult();
            }
        };
        Entry.TextChanged += (_, _) =>
        {
            ResetCopy();
            CopySourceButton.IsEnabled = !string.IsNullOrWhiteSpace(Entry.Text);
            Placeholder.Visibility = Entry.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Cancel(); ClearResult();
        };
        ClearButton.Click += (_, _) => { Entry.Clear(); Entry.Focus(); };
        TranslateButton.Click += async (_, _) => await SubmitAsync();
        PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
            { e.Handled = true; await SubmitAsync(); }
            else if (e.Key == Key.Escape && !PaneDivider.IsDragging) { e.Handled = true; Close(); }
        };
    }

    private void CopyText(Button button, string text, Func<string, string> copy)
    {
        if (!button.IsEnabled || string.IsNullOrWhiteSpace(text)) return;
        ResetCopy();
        string message = copy(text);
        copyFeedback = button;
        ((Path)button.Content).SetResourceReference(Path.DataProperty, message == "已复制" ? "TickGlyph" : "CopyFailedGlyph");
        button.ToolTip = message;
        AutomationProperties.SetItemStatus(button, message);
        copyTimer.Start();
    }

    private void ResetCopy()
    {
        if (copyFeedback is not { } button) return;
        copyTimer.Stop();
        ((Path)button.Content).ClearValue(Path.DataProperty);
        button.ClearValue(ToolTipProperty);
        AutomationProperties.SetItemStatus(button, "");
        copyFeedback = null;
    }

    internal void ApplyPreferences(TranslationPreferences value)
    {
        if (value.Model != preferences.Model || value.Thinking != preferences.Thinking)
        {
            // A selection changes only the next request. Do not replay or discard a finished result.
            if (translation?.Busy == true) Cancel(keepPrevious: true);
            if (!HasResult) ClearResult();
        }
        preferences = value;
    }

    internal void UpdateState(bool isPaused)
    {
        paused = isPaused;
        if (paused) { Cancel(); ClearResult(); Entry.Clear(); }
        Placeholder.Text = paused ? "划词已暂停，请在设置中重新开启。" : "输入或粘贴英文…";
        TranslateButton.IsEnabled = Entry.IsEnabled = !paused;
    }
    internal void ResetTranslation()
    {
        Cancel();
        ClearResult();
    }

    internal void HideForSelection()
    {
        Cancel();
        if (!IsVisible) return;
        if (OwnedWindows.OfType<DeepSeekSettings>().FirstOrDefault() is { } panel)
        {
            // Only dismiss a clean panel. Keep unfinished edits in the same
            // controls, without saving them or copying a key into the session.
            if (panel.CanReload(preferences, paused)) panel.CloseImmediately();
            else panel.Hide();
        }
        Hide();
    }

    internal void ResumeSettings()
    {
        if (OwnedWindows.OfType<DeepSeekSettings>().FirstOrDefault() is { IsVisible: false } panel)
        {
            panel.ShowActivated = false;
            panel.Show();
        }
    }

    // Set the input first. Its TextChanged handler resets the previous draft and session.
    internal void TakeSelection(Overlay view, SelectionTranslation active)
    {
        ResetTranslation();
        if (view.IsVisible) floatingOrigin = view.PointToScreen(new Point());
        Entry.Text = view.Original.Text;
        Entry.CaretIndex = 0;
        Entry.ScrollToHome();
        translation = active;
        Result.Text = view.Output.Text;
        Detail.Text = view.Detail.Text;
        HasResult = view.CopyButton.IsEnabled;
        Message.Foreground = view.Message.Foreground;
        Message.Text = active.Submitted && view.Message.Visibility == Visibility.Visible ? view.Message.Text : "";
        if (active.Submitted && !HasResult && !engines.CanTranslate(preferences))
            Message.Text = "请在设置中选择翻译引擎和模型。";
        TranslateButton.Content = active.Busy ? "取消翻译" : HasResult ? "重译"
            : active.Submitted && view.RetryButton.Visibility == Visibility.Visible ? "重试" : "翻译";
        view.Reset();
    }

    internal SelectionTranslation MoveTo(Overlay destination)
    {
        var active = translation ?? new SelectionTranslation(this);
        translation = null;
        active.MoveTo(destination, floatingOrigin);
        Entry.Clear();
        ClearResult();
        return active;
    }

    internal void Append(string delta)
    {
        if (Message.Text.Length > 0) Message.Text = "";
        TranslationSelection.Append(Result, delta);
    }

    internal void Finish(TranslationPlan plan)
    {
        TranslationSelection.Finish(Result, plan.Direct);
        Message.Text = "";
        Detail.Text = plan.Detail;
        HasResult = Result.Text.Length > 0;
    }

    internal void Error(string message)
    {
        Message.Foreground = (Brush)FindResource("Ink");
        Message.Text = (Result.Text.Length > 0 ? "翻译未完成。" : "") + message;
    }

    internal void EndRequest(SelectionTranslation active)
    {
        if (translation != active) return;
        TranslateButton.Content = HasResult ? "重译" : "重试";
    }
    private void ClearResult(bool newInput = true)
    {
        if (newInput)
        {
            translation = null;
            TranslateButton.Content = "翻译";
        }
        Result.Text = Message.Text = Detail.Text = "";
        HasResult = false;
        ReplyScroller.ScrollToHome();
    }
    internal void Cancel(bool keepPrevious = false)
    {
        if (translation is not { Busy: true } active) return;
        active.Cancel();
        if (keepPrevious && active.RestorePrevious("")) return;
        Result.Text = Detail.Text = "";
        Message.Text = "翻译已取消";
        TranslateButton.Content = "重试";
    }
    internal static string? InputWarning(string text) =>
        text.Length > SelectionText.MaxUnits ? "英文过长，请分段翻译。"
        : !SelectionReader.IsEnglishCandidate(text) ? "请输入需要翻译的英文。" : null;

    private async Task SubmitAsync()
    {
        if (paused) return;
        if (translation is { Busy: true }) { Cancel(keepPrevious: true); return; }
        if (InputWarning(Entry.Text) is { } warning) { Message.Text = warning; return; }
        var text = Entry.Text.Trim();
        if (!engines.CanTranslate(preferences)) { SettingsRequested?.Invoke(null); return; }
        ClearResult(newInput: false);
        Message.Foreground = (Brush)FindResource("Muted");
        translation ??= new SelectionTranslation(this);
        TranslateButton.Content = "取消翻译";
        Message.Text = TranslationEngines.WaitingMessage;
        await translation.RunAsync(engines, preferences, text, null);
    }
}
