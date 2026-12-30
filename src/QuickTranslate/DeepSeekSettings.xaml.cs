using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace QuickTranslate;

internal partial class DeepSeekSettings : Window
{
    private readonly TranslationEngines engines;
    internal TranslationPreferences Draft { get; private set; }
    internal bool Confirmed { get; private set; }
    internal bool FoldOnClose { get; set; }
    internal bool SelectionEnabled => SelectionOption.IsChecked == true;
    private readonly bool initialSelectionEnabled;
    private CancellationTokenSource? checking;
    private bool replacingKey;
    private ContextMenu? activeMenu;
    private (Button Owner, int Timestamp)? dismissedByPress;
    internal bool ModelsVerified { get; private set; }
    internal event Action? CredentialChanged;

    private enum Engine { None, DeepSeek, Codex }
    private Engine engine;
    private bool closing;

    private Engine InitialEngine(TranslationPreferences saved) => saved.IsCodex ? Engine.Codex :
        saved.IsCloud || engines.Configured || engines.KeyError != null ? Engine.DeepSeek : Engine.None;

    private bool UsingCodex => engine == Engine.Codex;
    private string[] Models => engine switch
    {
        Engine.Codex => engines.CodexModels,
        Engine.DeepSeek => engines.Models,
        _ => []
    };
    private bool Ready => UsingCodex ? engines.CodexReady : engine == Engine.DeepSeek && engines.Configured;
    private bool Selected => Ready && Models.Contains(Draft.Model);

    internal bool CanReload(TranslationPreferences saved, bool paused)
    {
        using var key = KeyEntry.SecurePassword;
        return !CodexConnectionDialog.IsOpen && activeMenu?.IsOpen != true && !replacingKey &&
            checking == null && key.Length == 0 && Feedback.Text.Length == 0 && engine == InitialEngine(saved) &&
            Draft == saved && ContextOption.IsChecked == saved.CloudContext && SelectionEnabled != paused;
    }

    internal DeepSeekSettings(TranslationEngines engines, string? requested, TranslationPreferences? initial = null, bool paused = false)
    {
        this.engines = engines;
        Draft = initial ?? new();
        if (ModelNames.IsCloudId(requested)) Draft = Draft.SelectModel(requested!);
        engine = InitialEngine(Draft);
        InitializeComponent();
        initialSelectionEnabled = !paused;
        SelectionOption.IsChecked = initialSelectionEnabled;
        SelectionOption.Checked += (_, _) => UpdateKeyInput();
        SelectionOption.Unchecked += (_, _) => UpdateKeyInput();
        ContextOption.IsChecked = Draft.IsCodex == UsingCodex && Draft.CloudContext;
        if (requested == "deepseek") SelectDeepSeek();
        SourceInitialized += (_, _) => AttachToOwner();
        Done.Click += (_, _) => Close();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (activeMenu is { IsOpen: true } menu) menu.IsOpen = false;
            else if (replacingKey) CancelReplacement();
            else Close();
        };
        Loaded += async (_, _) =>
        {
            if (requested == "codex" || (UsingCodex && !engines.CodexReady))
            {
                // Opening from the floating menu can coincide with the settings animation.
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                if (!closing && IsVisible) await SelectCodexAsync(interactive: requested == "codex");
            }
            else if (requested == "deepseek" && engines.Configured && engines.Models.Length == 0)
                await CheckAsync(false);
            else if (engine == Engine.None) EngineOption.Focus();
            else if (KeyField.Visibility == Visibility.Visible) KeyEntry.Focus();
        };
        InitializePicker(EngineOption, CreateEngineMenu);
        InitializePicker(ModelOption, CreateModelMenu);
        InitializePicker(ThinkingOption, CreateThinkingMenu);
        KeyEntry.PasswordChanged += (_, _) =>
        {
            Report("");
            UpdateKeyInput();
        };
        Verify.Click += async (_, _) =>
        {
            if (checking != null || KeyField.Visibility != Visibility.Visible) return;
            using (var key = KeyEntry.SecurePassword)
            {
                if (key.Length == 0)
                {
                    Report(replacingKey ? "请先粘贴新密钥。" : "请先粘贴密钥。", true);
                    KeyEntry.Focus();
                    return;
                }
            }
            await CheckAsync(true);
        };
        SaveSettings.Click += (_, _) => Confirm();
        ChangeKey.Click += (_, _) =>
        {
            replacingKey = true;
            Report("");
            Update();
            KeyEntry.Focus();
        };
        CancelChange.Click += (_, _) => CancelReplacement();
        GetKey.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo("https://platform.deepseek.com/api_keys") { UseShellExecute = true }); }
            catch (Exception) { Report("请在浏览器中访问 platform.deepseek.com/api_keys。", true); }
        };
        Update();
        if (engine == Engine.DeepSeek && engines.KeyError != null) Report(engines.KeyError, true);
    }

    internal void CloseImmediately()
    {
        FoldOnClose = false;
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;
        closing = true;
        if (activeMenu != null) activeMenu.IsOpen = false;
        checking?.Cancel();
        if (Confirmed && IsVisible && Owner is Home { IsVisible: true, WindowState: not WindowState.Minimized } home)
        {
            // An owned panel can be above another app while Home is below it.
            // Move Home just behind this panel before the fold cloaks its HWND.
            // Windows already in front of the panel must stay in front.
            var panel = new WindowInteropHelper(this).Handle;
            var editor = new WindowInteropHelper(home).Handle;
            if (panel != 0 && editor != 0)
            {
                const uint keepBoundsAndFocus = 0x0013; // NOSIZE | NOMOVE | NOACTIVATE
                Desktop.SetWindowPos(editor, panel, 0, 0, 0, 0, keepBoundsAndFocus);
                if (Desktop.GetForegroundWindow() == panel) home.Activate();
            }
        }
        // Capture the visible panel before clearing the password box or
        // resetting its validation message. Never delay the actual Close.
        if (FoldOnClose) ModeTransition.FoldSettings(this);
        KeyEntry.Clear();
    }

    private void CancelReplacement()
    {
        checking?.Cancel();
        replacingKey = false;
        KeyEntry.Clear();
        Report("");
        Update();
        ChangeKey.Focus();
    }

    private void Update()
    {
        bool deepSeek = engine == Engine.DeepSeek;
        bool configured = engines.Configured;
        bool showStatus = deepSeek && configured && !replacingKey;
        bool showEditor = deepSeek && !showStatus;
        // Switching engines adds or removes the key row, but leave a manually resized window alone.
        if (Height is 468 or 520)
        {
            double desired = deepSeek ? 520 : 468;
            if (Owner is { IsVisible: true } owner)
            {
                var area = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(owner).Handle).WorkingArea;
                desired = Math.Min(desired, area.Height / VisualTreeHelper.GetDpi(owner).DpiScaleY);
            }
            Height = desired;
        }
        EngineText.Text = engine == Engine.None ? "请选择翻译引擎" : engine.ToString();
        AutomationProperties.SetItemStatus(EngineOption, EngineText.Text);
        if (engine != Engine.None) SetEngineIcon(EngineIcon, engine);
        EngineIcon.Visibility = engine == Engine.None ? Visibility.Collapsed : Visibility.Visible;
        EngineOption.IsEnabled = checking == null;
        KeySection.Visibility = deepSeek ? Visibility.Visible : Visibility.Collapsed;
        KeyState.Text = configured ? "已配置" : engines.KeyError != null ? "读取失败" : "未配置";
        ConfiguredKey.Visibility = KeyState.Visibility = ChangeKey.Visibility = showStatus ? Visibility.Visible : Visibility.Collapsed;
        KeyEditor.Visibility = KeyField.Visibility = Verify.Visibility = showEditor ? Visibility.Visible : Visibility.Collapsed;
        Verify.IsDefault = showEditor;
        SaveSettings.IsDefault = !showEditor;
        GetKey.Visibility = deepSeek && !configured && engines.KeyError == null ? Visibility.Visible : Visibility.Collapsed;
        KeyPlaceholder.Text = replacingKey ? "粘贴新密钥" : "粘贴密钥";
        CancelChange.Visibility = replacingKey ? Visibility.Visible : Visibility.Collapsed;
        KeyEntry.IsEnabled = Verify.IsEnabled = ChangeKey.IsEnabled = checking == null;
        ReloadModels();
    }

    private void UpdateKeyInput()
    {
        using var key = KeyEntry.SecurePassword;
        KeyPlaceholder.Visibility = key.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SaveSettings.IsEnabled = checking == null && !replacingKey && key.Length == 0 &&
            (Selected || (!Draft.IsCloud && SelectionEnabled != initialSelectionEnabled));
    }

    private void AttachToOwner()
    {
        if (Owner is not { IsVisible: true } owner) return;
        var ownerHandle = new WindowInteropHelper(owner).Handle;
        var panelHandle = new WindowInteropHelper(this).Handle;
        var scale = VisualTreeHelper.GetDpi(owner);
        var work = System.Windows.Forms.Screen.FromHandle(ownerHandle).WorkingArea;
        DispatcherOperation? pending = null;
        bool onLeft = false;
        var home = owner as Home;
        // Keep the compact initial height, then preserve any manual resize.
        Height = Math.Min(Height, work.Height / scale.DpiScaleY);
        Follow();
        owner.LocationChanged += QueueFollow;
        owner.SizeChanged += QueueFollow;
        owner.StateChanged += QueueFollow;
        owner.DpiChanged += QueueFollow;
        if (home != null) home.NativeSizingChanged += OnSizing;
        DpiChanged += QueueFollow;
        StateChanged += QueueFollow;
        ContentRendered += QueueFollow;
        Closed += (_, _) =>
        {
            CancelFollow();
            owner.LocationChanged -= QueueFollow;
            owner.SizeChanged -= QueueFollow;
            owner.StateChanged -= QueueFollow;
            owner.DpiChanged -= QueueFollow;
            if (home != null) home.NativeSizingChanged -= OnSizing;
            DpiChanged -= QueueFollow;
            StateChanged -= QueueFollow;
            ContentRendered -= QueueFollow;
        };

        // Native WM_SIZE can render synchronously. Defer both axes until the
        // dispatcher can read the final rectangles for the whole burst.
        void QueueFollow(object? sender, EventArgs args)
        {
            pending ??= Dispatcher.InvokeAsync(Follow, DispatcherPriority.Render);
        }

        void CancelFollow()
        {
            pending?.Abort();
            pending = null;
        }

        void OnSizing(bool active)
        {
            if (active) return;
            // Commit the final position even if the mouse was released between frames.
            CancelFollow();
            Follow();
        }

        void Follow()
        {
            pending = null;
            if (owner.WindowState == WindowState.Minimized || WindowState != WindowState.Normal ||
                !Desktop.GetWindowRect(ownerHandle, out var main) ||
                !Desktop.GetWindowRect(panelHandle, out var panel)) return;

            // Use physical screen coordinates and move both axes in one native call.
            var area = System.Windows.Forms.Screen.FromHandle(ownerHandle).WorkingArea;
            int gap = (int)Math.Round(7 * VisualTreeHelper.GetDpi(owner).DpiScaleX);
            int width = panel.Right - panel.Left, height = panel.Bottom - panel.Top;
            int right = main.Right + gap, left = main.Left - gap - width;
            // Require a little extra space to switch back after crossing the right edge.
            // This prevents a few pixels of pointer jitter from flipping the panel repeatedly.
            int spare = area.Right - right - width;
            onLeft = left >= area.Left && spare < (onLeft ? 2 * gap : 0);
            int x = onLeft ? left : right;
            x = Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - width));
            int y = Math.Clamp(main.Top, area.Top, Math.Max(area.Top, area.Bottom - height));
            const uint moveOnly = 0x0001 | 0x0004 | 0x0010; // NOSIZE | NOZORDER | NOACTIVATE
            if (panel.Left != x || panel.Top != y)
                Desktop.SetWindowPos(panelHandle, 0, x, y, 0, 0, moveOnly);
        }
    }

    internal void ReloadModels()
    {
        bool selected = Selected;
        ModelOption.IsEnabled = checking == null && Ready && (!replacingKey || Models.Length > 0);
        ModelTitle.Opacity = ModelOption.IsEnabled ? 1 : .55;
        ModelText.Text = ModelNames.Full(selected ? Draft.Model : "");
        AutomationProperties.SetItemStatus(ModelOption, ModelText.Text);
        ContextOption.IsEnabled = checking == null && selected;
        ThinkingOption.IsEnabled = ContextOption.IsEnabled && ModelNames.Levels(Draft.Model).Length > 0;
        ThinkingTitle.Opacity = ThinkingOption.IsEnabled ? 1 : .55;
        ThinkingText.Text = selected && ModelNames.Levels(Draft.Model).Length > 0
            ? ModelNames.LevelLabel(Draft.Thinking, Draft.Model) : "—";
        AutomationProperties.SetItemStatus(ThinkingOption, ThinkingText.Text);
        UpdateKeyInput();
    }

    private static void SetEngineIcon(Image image, Engine type)
    {
        bool codex = type == Engine.Codex;
        image.Width = image.Height = codex ? 26 : 21;
        image.Margin = codex ? new Thickness(-2, 0, 5, 0) : new Thickness(0, 0, 8, 0);
        image.Source = codex ? CodexIcon : DeepSeekIcon;
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
    }

    private static readonly BitmapImage CodexIcon = new(new Uri("pack://application:,,,/BIN;component/Assets/Codex.png"));
    private static readonly BitmapImage DeepSeekIcon = new(new Uri("pack://application:,,,/BIN;component/Assets/DeepSeek.ico"));

    private void RememberContext()
    {
        if (Draft.IsCloud && Draft.IsCodex == UsingCodex)
            Draft = Draft with { CloudContext = ContextOption.IsChecked == true };
    }

    private void SelectDeepSeek()
    {
        if (engine != Engine.DeepSeek)
        {
            RememberContext();
            engine = Engine.DeepSeek;
            RestoreDeepSeekModel();
            ContextOption.IsChecked = !Draft.IsCodex && Draft.CloudContext;
        }
        Report(engines.KeyError ?? "", engines.KeyError != null);
        Update();
        if (KeyField.IsVisible) KeyEntry.Focus();
    }

    private void RestoreDeepSeekModel()
    {
        // An existing key can have an empty model history, e.g. if it was verified
        // without saving the settings. Never guess a replacement for a removed model.
        if (!Draft.IsCodex || !engines.Configured) return;
        var previous = Draft.RememberedModel(false);
        if (previous.Length == 0 && engines.Models.Length > 0) previous = engines.Models[0];
        if (!engines.Models.Contains(previous)) return;
        Draft = Draft.SelectModel(previous);
        ContextOption.IsChecked = Draft.CloudContext;
    }

    private async Task SelectCodexAsync(bool refresh = false, bool interactive = true)
    {
        if (checking != null || closing) return;
        if (!Draft.CodexApproved && !engines.CodexReady)
        {
            if (!IsVisible || !CodexConnectionDialog.Confirm(this) || closing) return;
        }
        using var job = checking = new CancellationTokenSource();
        try
        {
            if (!engines.CodexReady || refresh)
            {
                Update();
                Report(interactive ? "正在连接 Codex，如打开浏览器请完成授权…" : "正在连接 Codex…");
                await engines.ConnectCodexAsync(job.Token, interactive);
            }
            if (job.IsCancellationRequested) return;
            if (!engines.CodexReady || engines.CodexModels.Length == 0)
                throw new InvalidOperationException("没有可用的 Codex 模型。");
            RememberContext();
            var previous = Draft.RememberedModel(true);
            string model = previous.Length > 0 ? previous : engines.CodexDefault;
            // Do not silently replace an existing model that disappeared from this account.
            if (previous.Length == 0 && !engines.CodexModels.Contains(model)) model = engines.CodexModels[0];
            var next = Draft.SelectModel(model);
            engine = Engine.Codex;
            replacingKey = false;
            KeyEntry.Clear();
            Draft = next;
            ContextOption.IsChecked = Draft.CloudContext;
            Report(Selected ? "" : "原模型不可用，请重新选择翻译模型。");
        }
        catch (OperationCanceledException)
        {
            if (!job.IsCancellationRequested) Report("Codex 连接已取消，请重新选择 Codex。", true, highlightKey: false);
        }
        catch (InvalidOperationException ex)
        {
            if (!job.IsCancellationRequested)
                Report(ex.Message.Contains("Codex") ? ex.Message : "Codex 连接失败。" + ex.Message, true, highlightKey: false);
        }
        finally
        {
            checking = null;
            if (!closing) Update();
        }
    }

    private void InitializePicker(Button owner, Func<ContextMenu> create)
    {
        owner.PreviewMouseLeftButtonDown += (_, e) =>
        {
            // The captured menu dismisses on press, before its owner's Click.
            if (dismissedByPress == (owner, e.Timestamp)) e.Handled = true;
            dismissedByPress = null;
        };
        owner.Click += (_, _) =>
        {
            if (activeMenu is { IsOpen: true } previous)
            {
                previous.IsOpen = false;
                if (previous.PlacementTarget == owner) return;
            }
            var menu = activeMenu = create();
            menu.Closed += (_, _) => { if (activeMenu == menu) activeMenu = null; };
            menu.IsOpen = true;
        };
    }

    private ContextMenu CreateMenu(Button owner)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = owner, Placement = PlacementMode.Custom,
            Width = Math.Max(210, owner.ActualWidth + 10), Style = (Style)FindResource("ChoiceMenu"),
            CustomPopupPlacementCallback = (size, anchor, _) =>
            [
                new CustomPopupPlacement(new Point(anchor.Width - size.Width + 5, anchor.Height - 4), PopupPrimaryAxis.Horizontal),
                new CustomPopupPlacement(new Point(anchor.Width - size.Width + 5, -size.Height + 7), PopupPrimaryAxis.Horizontal)
            ]
        };
        menu.AddHandler(Mouse.PreviewMouseDownOutsideCapturedElementEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left) dismissedByPress = (owner, e.Timestamp);
        }), handledEventsToo: true);
        return menu;
    }

    internal ContextMenu CreateEngineMenu()
    {
        var menu = CreateMenu(EngineOption);
        foreach (var type in new[] { Engine.Codex, Engine.DeepSeek })
        {
            var image = new Image();
            SetEngineIcon(image, type);
            var item = new MenuItem
            {
                Header = type.ToString(), Icon = image, Tag = type == Engine.Codex ? "codex" : "deepseek",
                InputGestureText = type == Engine.Codex ? "ChatGPT 账号" : "API Key",
                IsChecked = engine == type, MinHeight = 42
            };
            item.Click += async (_, _) =>
            {
                if (checking != null || closing) return;
                if (type == Engine.Codex)
                {
                    if (!UsingCodex || !engines.CodexReady) await SelectCodexAsync();
                }
                else
                {
                    SelectDeepSeek();
                    if (engines.Configured && engines.Models.Length == 0 && !replacingKey) await CheckAsync(false);
                }
            };
            menu.Items.Add(item);
        }
        return menu;
    }

    internal ContextMenu CreateThinkingMenu()
    {
        var menu = CreateMenu(ThinkingOption);
        if (!Selected) return menu;
        var model = Draft.Model;
        foreach (var level in ModelNames.Levels(model))
        {
            var item = new MenuItem { Header = ModelNames.LevelLabel(level, model), Tag = level, IsChecked = level == Draft.Thinking };
            item.Click += (_, _) =>
            {
                if (checking != null || !Selected || model != Draft.Model) return;
                Draft = Draft.WithThinking(level);
                ReloadModels();
            };
            menu.Items.Add(item);
        }
        return menu;
    }

    internal ContextMenu CreateModelMenu()
    {
        var menu = CreateMenu(ModelOption);
        if (!Ready) return menu;
        var original = engine;
        foreach (var id in Models)
        {
            var choice = new MenuItem { Header = ModelNames.Full(id), Tag = id, IsChecked = id == Draft.Model };
            choice.Click += (_, _) =>
            {
                // A startup refresh may have changed the account list while the menu was open.
                if (checking != null || original != engine || !Models.Contains(id)) return;
                RememberContext();
                Draft = Draft.SelectModel(id);
                ContextOption.IsChecked = Draft.CloudContext;
                if (!replacingKey) Report("");
                ReloadModels();
            };
            menu.Items.Add(choice);
        }
        if (!replacingKey)
        {
            if (menu.Items.Count != 0) menu.Items.Add(new Separator { Style = (Style)FindResource("ChoiceDivider") });
            var refresh = new MenuItem { Header = "刷新模型" };
            refresh.Click += async (_, _) =>
            {
                if (original != engine) return;
                if (UsingCodex) await SelectCodexAsync(refresh: true);
                else await CheckAsync(false);
            };
            menu.Items.Add(refresh);
        }
        return menu;
    }

    private void Confirm()
    {
        if (!SaveSettings.IsEnabled) return;
        if (Draft.IsCloud && !Selected)
        {
            Report("请选择翻译模型。");
            return;
        }
        Draft = Draft with { CloudContext = ContextOption.IsChecked == true && Draft.IsCloud };
        Confirmed = true;
        Close();
    }

    private void Report(string text, bool error = false, bool highlightKey = true)
    {
        Feedback.Foreground = (Brush)FindResource(error ? "KeyErrorBrush" : "Muted");
        Feedback.Text = text;
        Feedback.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (error && highlightKey && KeyField.Visibility == Visibility.Visible) KeyField.BorderBrush = (Brush)FindResource("KeyErrorBorder");
        else KeyField.ClearValue(Border.BorderBrushProperty);
        if (error && IsLoaded) Dispatcher.InvokeAsync(() => Feedback.BringIntoView(), DispatcherPriority.Loaded);
    }

    private async Task CheckAsync(bool save)
    {
        if (checking != null || engine != Engine.DeepSeek || closing) return;
        using var job = checking = new CancellationTokenSource();
        Update();
        Report(save ? "正在验证密钥…" : "正在刷新模型列表…");
        try
        {
            await engines.RefreshAsync(save ? KeyEntry.Password : null, job.Token);
            if (job.IsCancellationRequested) return;
            ModelsVerified = true;
            if (save)
            {
                replacingKey = false;
                KeyEntry.Clear();
                CredentialChanged?.Invoke();
                ContextOption.IsChecked = false;
                Draft = Draft.WithoutDeepSeekContext();
                Report(engines.Models.Contains(Draft.Model) ? "" : "密钥已保存，请选择翻译模型。");
            }
            else
            {
                RestoreDeepSeekModel();
                Report(Selected ? "" : "请选择翻译模型。");
            }
        }
        catch (OperationCanceledException) { }
        catch (InvalidOperationException e)
        {
            if (job.IsCancellationRequested) return;
            Report(e.Message, true);
        }
        finally
        {
            checking = null;
            Update();
            if (save && !job.IsCancellationRequested && IsActive)
            {
                if (KeyField.Visibility == Visibility.Visible)
                {
                    KeyEntry.Focus();
                    KeyEntry.SelectAll();
                }
                else ModelOption.Focus();
            }
        }
    }
}
