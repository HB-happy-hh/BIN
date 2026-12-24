using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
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
    private int? dismissedByPress;
    internal bool ModelsVerified { get; private set; }
    internal event Action? CredentialChanged;

    internal bool CanReload(TranslationPreferences saved, bool paused)
    {
        using var key = KeyEntry.SecurePassword;
        return activeMenu?.IsOpen != true && !replacingKey && checking == null && key.Length == 0 && Feedback.Text.Length == 0 &&
            Draft == saved && ContextOption.IsChecked == saved.CloudContext && SelectionEnabled != paused;
    }

    internal DeepSeekSettings(TranslationEngines engines, string? requested, TranslationPreferences? initial = null, bool paused = false)
    {
        this.engines = engines;
        Draft = initial ?? new();
        if (requested != null) Draft = Draft.SelectModel(requested);
        InitializeComponent();
        initialSelectionEnabled = !paused;
        SelectionOption.IsChecked = initialSelectionEnabled;
        SelectionOption.Checked += (_, _) => UpdateKeyInput();
        SelectionOption.Unchecked += (_, _) => UpdateKeyInput();
        ContextOption.IsChecked = Draft.CloudContext;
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
        Loaded += (_, _) => { if (!engines.Configured) KeyEntry.Focus(); };
        InitializeModelPicker();
        InitializeThinkingOptions();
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
        if (engines.KeyError != null) Report(engines.KeyError, true);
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
        bool configured = engines.Configured;
        bool showStatus = configured && !replacingKey;
        KeyState.Text = configured ? "已配置" : engines.KeyError != null ? "读取失败" : "未配置";
        ConfiguredKey.Visibility = KeyState.Visibility = ChangeKey.Visibility = showStatus ? Visibility.Visible : Visibility.Collapsed;
        KeyEditor.Visibility = KeyField.Visibility = Verify.Visibility = showStatus ? Visibility.Collapsed : Visibility.Visible;
        Verify.IsDefault = !showStatus;
        SaveSettings.IsDefault = showStatus;
        GetKey.Visibility = !configured && engines.KeyError == null ? Visibility.Visible : Visibility.Collapsed;
        KeyPlaceholder.Text = replacingKey ? "粘贴新密钥" : "粘贴密钥";
        CancelChange.Visibility = replacingKey ? Visibility.Visible : Visibility.Collapsed;
        KeyEntry.IsEnabled = Verify.IsEnabled = ChangeKey.IsEnabled = checking == null;
        UpdateKeyInput();
        ReloadModels();
    }

    private void UpdateKeyInput()
    {
        using var key = KeyEntry.SecurePassword;
        KeyPlaceholder.Visibility = key.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        KeyHint.Visibility = Feedback.Text.Length == 0 ? GetKey.Visibility : Visibility.Collapsed;
        // Before setup, the selection switch is the only preference that can change.
        SaveSettings.IsEnabled = checking == null && !replacingKey && key.Length == 0 &&
            (engines.Configured || SelectionEnabled != initialSelectionEnabled);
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
        bool selected = engines.Models.Contains(Draft.Model);
        ModelOption.IsEnabled = checking == null && engines.Configured && (!replacingKey || engines.Models.Length > 0);
        ModelTitle.Opacity = ModelOption.IsEnabled ? 1 : .55;
        ModelText.Text = ModelNames.Full(selected ? Draft.Model : "");
        AutomationProperties.SetItemStatus(ModelOption, ModelText.Text);
        ThinkingOption.IsEnabled = ContextOption.IsEnabled = checking == null && selected;
        ThinkingTitle.Opacity = ThinkingOption.IsEnabled ? 1 : .55;
        var level = selected ? Draft.Thinking : ThinkingLevel.Off;
        foreach (RadioButton option in ThinkingOption.Children)
            option.IsChecked = Equals(option.Tag, level);
        AutomationProperties.SetItemStatus(ThinkingOption, ModelNames.LevelLabel(level));
    }

    private void InitializeThinkingOptions()
    {
        foreach (var level in Enum.GetValues<ThinkingLevel>())
        {
            var option = new RadioButton
            {
                Content = ModelNames.LevelLabel(level), Tag = level, IsTabStop = false,
                Style = (Style)FindResource("ThinkingSegment")
            };
            option.Checked += (_, _) =>
            {
                option.IsTabStop = true;
                if (!ThinkingOption.IsEnabled || Draft.Thinking == level) return;
                Draft = Draft.WithThinking(level);
                AutomationProperties.SetItemStatus(ThinkingOption, ModelNames.LevelLabel(level));
            };
            option.Unchecked += (_, _) => option.IsTabStop = false;
            // Star columns distribute leftover physical pixels at fractional DPI
            // instead of independently rounding each segment to the same width.
            Grid.SetColumn(option, ThinkingOption.ColumnDefinitions.Count);
            ThinkingOption.ColumnDefinitions.Add(new ColumnDefinition());
            ThinkingOption.Children.Add(option);
        }
        ThinkingOption.PreviewKeyDown += (_, e) =>
        {
            if (e.OriginalSource is not RadioButton current || Keyboard.Modifiers != ModifierKeys.None) return;
            var options = ThinkingOption.Children;
            int index = options.IndexOf(current);
            int next = e.Key switch
            {
                Key.Left or Key.Up => (index + options.Count - 1) % options.Count,
                Key.Right or Key.Down => (index + 1) % options.Count,
                Key.Home => 0,
                Key.End => options.Count - 1,
                _ => -1
            };
            if (next < 0) return;
            e.Handled = true;
            var option = (RadioButton)options[next];
            option.IsChecked = true;
            option.Focus();
        };
    }

    private void InitializeModelPicker()
    {
        ModelOption.PreviewMouseLeftButtonDown += (_, e) =>
        {
            // WPF dismisses a captured menu on press, before the underlying button's Click.
            if (dismissedByPress == e.Timestamp) e.Handled = true;
            dismissedByPress = null;
        };
        ModelOption.Click += (_, _) =>
        {
            if (activeMenu is { IsOpen: true } previous)
            {
                previous.IsOpen = false;
                return;
            }
            var menu = activeMenu = CreateModelMenu();
            menu.Closed += (_, _) => { if (activeMenu == menu) activeMenu = null; };
            menu.IsOpen = true;
        };
    }

    internal ContextMenu CreateModelMenu()
    {
        var menu = new ContextMenu
        {
            PlacementTarget = ModelOption, Placement = PlacementMode.Custom,
            Width = Math.Max(210, ModelOption.ActualWidth + 10), Style = (Style)FindResource("ChoiceMenu"),
            CustomPopupPlacementCallback = (size, anchor, _) =>
            [
                new CustomPopupPlacement(new Point(anchor.Width - size.Width + 5, anchor.Height - 4), PopupPrimaryAxis.Horizontal),
                new CustomPopupPlacement(new Point(anchor.Width - size.Width + 5, -size.Height + 7), PopupPrimaryAxis.Horizontal)
            ]
        };
        menu.AddHandler(Mouse.PreviewMouseDownOutsideCapturedElementEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left) dismissedByPress = e.Timestamp;
        }), handledEventsToo: true);
        if (!engines.Configured) return menu;
        foreach (var id in engines.Models)
        {
            var choice = new MenuItem { Header = ModelNames.Full(id), Tag = id, IsChecked = id == Draft.Model };
            choice.Click += (_, _) =>
            {
                // A startup refresh may have changed the account list while the menu was open.
                if (checking != null || !engines.Models.Contains(id)) return;
                Draft = Draft.SelectModel(id);
                if (!replacingKey) Report("");
                ReloadModels();
            };
            menu.Items.Add(choice);
        }
        if (!replacingKey)
        {
            if (menu.Items.Count != 0) menu.Items.Add(new Separator { Style = (Style)FindResource("ChoiceDivider") });
            var refresh = new MenuItem { Header = "刷新模型" };
            refresh.Click += async (_, _) => await CheckAsync(false);
            menu.Items.Add(refresh);
        }
        return menu;
    }

    private void Confirm()
    {
        if (!SaveSettings.IsEnabled) return;
        if (engines.Configured && !engines.Models.Contains(Draft.Model))
        {
            Report("请选择翻译模型。");
            return;
        }
        Draft = Draft with { CloudContext = ContextOption.IsChecked == true && Draft.IsCloud };
        Confirmed = true;
        Close();
    }

    private void Report(string text, bool error = false)
    {
        Feedback.Foreground = (Brush)FindResource(error ? "KeyErrorBrush" : "Muted");
        Feedback.Text = text;
        Feedback.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        KeyHint.Visibility = text.Length == 0 ? GetKey.Visibility : Visibility.Collapsed;
        if (error && KeyField.Visibility == Visibility.Visible) KeyField.BorderBrush = (Brush)FindResource("KeyErrorBorder");
        else KeyField.ClearValue(Border.BorderBrushProperty);
        if (error && IsLoaded) Dispatcher.InvokeAsync(() => KeySection.BringIntoView(), DispatcherPriority.Loaded);
    }

    private async Task CheckAsync(bool save)
    {
        if (checking != null) return;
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
                Draft = Draft with { CloudContext = false };
                Report(engines.Models.Contains(Draft.Model) ? "" : "密钥已保存，请选择翻译模型。");
            }
            else Report("已更新模型列表。");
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
