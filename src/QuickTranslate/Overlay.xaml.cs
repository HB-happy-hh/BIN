using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Button = System.Windows.Controls.Button;
using Canvas = System.Windows.Controls.Canvas;
using Dock = System.Windows.Controls.Dock;
using DockPanel = System.Windows.Controls.DockPanel;
using Grid = System.Windows.Controls.Grid;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;
using MenuItem = System.Windows.Controls.MenuItem;
using ApplicationCommands = System.Windows.Input.ApplicationCommands;
using PixelRect = System.Drawing.Rectangle;
using Screen = System.Windows.Forms.Screen;

namespace QuickTranslate;

public partial class Overlay : Window
{
    private SelectionSnapshot? current;
    private Overlay? resultWindow;
    private Point release;
    private nint hwnd;
    private bool relocating;
    private string model = "";
    private ThinkingLevel thinking;
    private bool configured;
    // Drag offsets are logical pixels. The pointer and window origin are screen pixels.
    private readonly record struct Pin(Point Pointer, Vector Offset);
    private Pin? grab;
    private Pin? manualPosition;
    private Point? sourceWindowOrigin;
    private (Rect Bounds, Rect Line)? miniAnchor;
    private FrameworkElement? capturedHandle;
    private readonly record struct ResizeStart(int X, int Y, PixelRect Window, Size Size, Size Minimum,
        double Scale, PixelRect Area)
    {
        private int MaxWidth => X < 0 ? Window.Right - Area.Left : Area.Right - Window.Left;
        private int MaxHeight => Y < 0 ? Window.Bottom - Area.Top : Area.Bottom - Window.Top;

        // Anchor the opposite corner in screen pixels, including on monitors with negative coordinates.
        private PixelRect AtSize(int width, int height) => new(
            X < 0 ? Window.Right - width : Window.Left,
            Y < 0 ? Window.Bottom - height : Window.Top, width, height);

        internal PixelRect Target(Vector delta)
        {
            int minWidth = Window.Width + (int)Math.Round((Minimum.Width - Size.Width) * Scale);
            int minHeight = Window.Height + (int)Math.Round((Minimum.Height - Size.Height) * Scale);
            return AtSize(
                X == 0 ? Window.Width : Math.Clamp(Window.Width + X * (int)Math.Round(delta.X), minWidth, Math.Max(minWidth, MaxWidth)),
                Y == 0 ? Window.Height : Math.Clamp(Window.Height + Y * (int)Math.Round(delta.Y), minHeight, Math.Max(minHeight, MaxHeight)));
        }

        // Grow only the exhausted axis. Shrinking and reversing direction reuse the same surface.
        internal PixelRect Reserve(PixelRect surface, PixelRect target)
        {
            const int sparePixels = 192;
            static int Grow(int current, int requested, int limit) => requested <= current
                ? current : Math.Max(requested, Math.Min(limit, requested + sparePixels));
            return AtSize(Grow(surface.Width, target.Width, MaxWidth), Grow(surface.Height, target.Height, MaxHeight));
        }
    }
    private ResizeStart? resize;
    private PixelRect resizeSurface, resizeTarget;
    private Vector? pendingResize;
    private Vector lastResize;
    private (double From, double To, long Start)? heightTween;
    private double preferredWidth = 488, preferredHeight = double.NaN;
    private Size? preferredMini;
    internal readonly record struct ViewSizes(double Width, double Height, Size? Mini);
    internal ViewSizes PreferredSizes
    {
        get => new(preferredWidth, preferredHeight, preferredMini);
        set => (preferredWidth, preferredHeight, preferredMini) = value;
    }
    private System.Windows.Controls.Border ActiveCard => IsMini ? MiniCard : Card;
    private bool moved;
    internal bool IsDragging => grab.HasValue;
    internal event Action<bool>? DragChanged;
    internal event Action? Translate;
    internal event Action? Dismiss;
    internal event Action? CopyRequested;
    internal event Action? AlternateRequested;
    internal event Action<bool>? EngineRequested;
    internal event Action<string, ThinkingLevel>? ModelRequested;
    internal event Action? HomeRequested;
    internal event Action<string?>? SettingsRequested;
    internal bool IsChip => IsVisible && Chip.IsVisible;
    internal bool IsMini => MiniCard.Visibility == Visibility.Visible;
    internal bool IsPinned => IsVisible && (Card.IsVisible || MiniCard.IsVisible);
    internal bool AnimateModeChanges { get; set; }

    internal bool TryAccept(Overlay offer, SelectionSnapshot? verified, Home? home = null)
    {
        if (!offer.IsChip || offer.current is not { } original || verified == null || !SelectionReader.Same(original, verified))
            return false;
        // Leave a draft visible until a new selection has actually passed verification.
        home?.HideForSelection();
        // Keep the same result HWND and any manual placement. Never store the optional context.
        current = original;
        release = offer.release;
        sourceWindowOrigin = WindowOrigin(original);
        AnchorMini(IsMini);
        Begin(original.RawText);
        return true;
    }

    internal bool ChipCanReceiveClick()
    {
        if (!IsChip || !Chip.IsEnabled || !Chip.IsHitTestVisible || Chip.ActualWidth <= 0 || Chip.ActualHeight <= 0)
            return false;
        var point = Chip.PointToScreen(new Point(Chip.ActualWidth / 2, Chip.ActualHeight / 2));
        return Desktop.WindowFromPoint(Desktop.ToXY(point)) == hwnd;
    }

    private readonly DispatcherTimer copyTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private readonly DispatcherTimer hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(165) };
    private Button? pendingBranch;

    internal Overlay()
    {
        InitializeComponent();
        ReadingArea.View = this;
        MiniBody.MaxHeight = MiniPreviewHeight(double.PositiveInfinity);
        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            Desktop.SetStyle(hwnd, -20, Desktop.GetStyle(hwnd, -20) | (nint)0x08000080);
            HwndSource.FromHwnd(hwnd)?.AddHook(Filter);
        };
        SizeChanged += (_, _) => { if (resize == null) Place(); };
        DpiChanged += (_, e) =>
        {
            // Image raises the same routed event when measuring an engine logo
            // for the first time. Only a DPI change of the overlay moves menus.
            if (e.OriginalSource != this) return;
            CloseMenus();
            Dispatcher.InvokeAsync(Place, DispatcherPriority.Loaded);
        };
        AttachDrag(DragHandle);
        AttachDrag(MiniDragHandle);
        // Keep the selection chip and toolbar non-activating. Only a deliberate click
        // in the read-only editor should give WPF its native selection and copy keys.
        foreach (var editor in new[] { Output, Original, MiniOutput, MiniOriginal })
        {
            editor.PreviewMouseDown += (_, e) =>
            {
                for (var node = e.OriginalSource as Visual; node != null && node != editor;
                     node = VisualTreeHelper.GetParent(node) as Visual)
                    if (node is ScrollBar) return;
                if (!IsActive) Activate();
                if (!editor.IsKeyboardFocused) editor.Focus();
            };
        }
        SetMiniMenu(MiniOutput, false);
        SetMiniMenu(MiniOriginal, true);
        MiniOutput.TextChanged += (_, _) => { if (!IsMiniOriginal) LayoutMini(); };
        foreach (FrameworkElement edge in ResizeFrame.Children) AttachDrag(edge);
        foreach (FrameworkElement edge in MiniResizeFrame.Children) AttachDrag(edge);
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) return;
            ModeTransition.CancelFor(this);
            CloseMenus();
            EndDrag();
            FinishHeightFit();
            copyTimer.Stop();
        };
        Chip.Click += (_, _) => Translate?.Invoke();
        RetryButton.Click += (_, _) => Translate?.Invoke();
        CloseButton.Click += (_, _) => Dismiss?.Invoke();
        LogoButton.Click += (_, _) => HomeRequested?.Invoke();
        MaximizeButton.Click += (_, _) => HomeRequested?.Invoke();
        CopyButton.Click += (_, _) => CopyRequested?.Invoke();
        MiniCopyButton.Click += (_, _) => CopyRequested?.Invoke();
        copyTimer.Tick += (_, _) => ResetCopy();
        AlternateButton.Click += (_, _) => AlternateRequested?.Invoke();
        MiniButton.Click += (_, _) => SwitchMini(true);
        ExpandButton.Click += (_, _) => SwitchMini(false);
        OriginalButton.Click += (_, _) => ShowOriginal(OriginalBox.Visibility != Visibility.Visible);
        InitializePicker();
        ApplyModels("", ThinkingLevel.Off, [], false);
    }

    private void ShowOriginal(bool open)
    {
        FinishHeightFit();
        OriginalBox.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        OriginalLabel.Text = open ? "收起原文" : "查看原文";
        OriginalChevron.RenderTransform = open ? new RotateTransform(180) : Transform.Identity;
        double line = TextBlock.GetLineHeight(Output), sourceLine = TextBlock.GetLineHeight(Original);
        TranslationRow.MinHeight = open ? line : 0;
        OriginalRow.MinHeight = open ? sourceLine : 0;
        TranslationRow.Height = new GridLength(line, GridUnitType.Star);
        OriginalRow.Height = open ? new GridLength(sourceLine, GridUnitType.Star) : new GridLength(0);
        Card.MinHeight = open ? 190 : 0;
    }

    private void AttachDrag(FrameworkElement handle)
    {
        // Both input paths use screen pixels while the resize surface can change origin.
        Point Pointer(System.Windows.Input.MouseEventArgs e) =>
            resize != null && Desktop.GetCursorPos(out var cursor) ? cursor.Point : PointToScreen(e.GetPosition(this));

        handle.PreviewMouseLeftButtonDown += (_, e) =>
        {
            BeginDrag(PointToScreen(e.GetPosition(this)), handle);
            e.Handled = true;
        };
        handle.PreviewMouseMove += (_, e) =>
        {
            if (IsDragging) MoveDrag(Pointer(e));
        };
        handle.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!IsDragging) return;
            MoveDrag(Pointer(e));
            EndDrag();
            e.Handled = true;
        };
        handle.LostMouseCapture += (_, _) => EndDrag();
    }

    // Changing the view must not replace the selection, the session, or the ongoing stream.
    private void SwitchMini(bool mini)
    {
        if (mini == IsMini) return;
        if (!AnimateModeChanges || !IsPinned) { SetMini(mini); return; }
        CloseMenus();
        EndDrag();
        FinishHeightFit();
        ModeTransition.Switch(this, this, () => SetMini(mini));
    }

    private void SetMini(bool mini)
    {
        CloseMenus();
        EndDrag();
        FinishHeightFit();
        ActiveCard.ClearValue(MaxHeightProperty);
        if (!mini) ShowMiniOriginal(false);
        AnchorMini(mini);
        Card.Visibility = mini ? Visibility.Collapsed : Visibility.Visible;
        MiniCard.Visibility = mini ? Visibility.Visible : Visibility.Collapsed;
        LayoutMini();
        if (IsVisible) { UpdateLayout(); Place(); }
    }

    private static Point? WindowOrigin(SelectionSnapshot? source) =>
        source != null && source.Window != 0 && NativeSelection.Pid(source.Window) == source.ProcessId &&
        Desktop.GetWindowRect(source.Window, out var window) ? new Point(window.Left, window.Top) : null;

    private void AnchorMini(bool attach)
    {
        miniAnchor = null;
        MiniTip.Visibility = Visibility.Collapsed;
        if (!attach || current == null || current.Bounds.IsEmpty) return;
        var bounds = current.Bounds;
        var line = current.Anchor.IsEmpty ? bounds : current.Anchor;
        if (sourceWindowOrigin is { } original)
        {
            if (WindowOrigin(current) is not { } now) return;
            bounds.Offset(now - original);
            line.Offset(now - original);
        }
        miniAnchor = (bounds, line);
    }

    internal void ShowMiniTip(MiniPlacement placement)
    {
        if (placement.PointerSide is not { } side)
        {
            MiniTip.Visibility = Visibility.Collapsed;
            return;
        }
        double along = placement.Offset;
        var (x, y, angle) = side switch
        {
            Dock.Left => (1d, along, -90),
            Dock.Right => (MiniCard.ActualWidth - 1, along, 90),
            Dock.Top => (along, 1d, 0),
            _ => (along, MiniCard.ActualHeight - 1, 180)
        };
        // Rotate about the middle of the triangle's base, one pixel inside the card.
        Canvas.SetLeft(MiniTip, MiniCard.Margin.Left + x - 9);
        Canvas.SetTop(MiniTip, MiniCard.Margin.Top + y - 10);
        MiniTip.RenderTransform = new RotateTransform(angle, 9, 10);
        MiniTip.Visibility = Visibility.Visible;
    }

    internal bool IsMiniOriginal => MiniOriginal.Visibility == Visibility.Visible;

    private void SetMiniMenu(TextBox editor, bool original)
    {
        var toggle = new MenuItem { Header = original ? "查看译文" : "查看原文" };
        toggle.Click += (_, _) => ShowMiniOriginal(!original);
        var menu = new System.Windows.Controls.ContextMenu();
        menu.Items.Add(new MenuItem { Header = "复制", Command = ApplicationCommands.Copy, CommandTarget = editor });
        menu.Items.Add(new MenuItem { Header = "全选", Command = ApplicationCommands.SelectAll, CommandTarget = editor });
        menu.Items.Add(new System.Windows.Controls.Separator());
        menu.Items.Add(toggle);
        menu.Opened += (_, _) => toggle.IsEnabled = original || Original.Text.Length > 0;
        editor.ContextMenu = menu;
    }

    private void ShowMiniOriginal(bool show)
    {
        if (show == IsMiniOriginal || (show && Original.Text.Length == 0)) return;
        FinishHeightFit();
        MiniOriginal.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        MiniTranslation.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        if (double.IsNaN(MiniCard.Height)) MiniBody.MaxHeight = MiniPreviewHeight(double.PositiveInfinity);
        AutomationProperties.SetName(MiniCopyButton, show ? "复制原文" : "复制译文");
        ResetCopy();
        LayoutMini();
    }

    private void LayoutMini()
    {
        if (!IsMini) return;
        var editor = IsMiniOriginal ? MiniOriginal : MiniOutput;
        double oneLine = TextBlock.GetLineHeight(editor) +
            MiniBody.Margin.Top + MiniBody.Margin.Bottom + MiniCard.BorderThickness.Top + MiniCard.BorderThickness.Bottom;
        double footerMinimum = oneLine + MiniActions.MinHeight;
        double width = double.IsNaN(MiniCard.Width) ? MiniCard.MaxWidth : MiniCard.Width;
        var text = editor.Text;
        bool multiline = text.Length > 128 || text.Contains('\n') || text.Contains('\r');
        if (!multiline && text.Length > 0)
        {
            // Test the one-line layout against the available width, never the previous
            // wrapped width. Keep this probe bounded even while a long answer streams.
            var room = width - MiniActions.MinWidth - MiniBody.Margin.Left - MiniBody.Margin.Right - 6;
            multiline = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface(editor.FontFamily, editor.FontStyle, editor.FontWeight, editor.FontStretch),
                    editor.FontSize, editor.Foreground, VisualTreeHelper.GetDpi(this).PixelsPerDip)
                    .WidthIncludingTrailingWhitespace > room;
        }
        MiniCard.MinHeight = multiline ? footerMinimum : oneLine;
        bool stacked = multiline || MiniCard.Height >= footerMinimum;
        DockPanel.SetDock(MiniActions, stacked ? Dock.Bottom : Dock.Right);
        MiniRule.Visibility = stacked ? Visibility.Visible : Visibility.Collapsed;
        MiniDivider.Visibility = stacked ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void CopyFeedback(string message)
    {
        copyTimer.Stop();
        bool success = message == "已复制";
        CopyLabel.Text = success ? message : "复制失败";
        CopyIcon.Data = MiniCopyIcon.Data = (Geometry)FindResource(success ? "TickGlyph" : "CopyFailedGlyph");
        MiniCopyButton.ToolTip = message;
        copyTimer.Start();
    }

    private void ResetCopy()
    {
        copyTimer.Stop();
        CopyIcon.SetResourceReference(System.Windows.Shapes.Path.DataProperty, "CopyGlyph");
        MiniCopyIcon.SetResourceReference(System.Windows.Shapes.Path.DataProperty, "CopyGlyph");
        CopyLabel.Text = "复制";
        MiniCopyButton.ToolTip = IsMiniOriginal ? "复制原文" : "复制译文";
    }

    private void InitializePicker()
    {
        ModelPopup.CustomPopupPlacementCallback = PlaceModels;
        ModelPopup.Closed += (_, _) => HideBranches();
        ModelPopup.Opened += (_, _) =>
        {
            bool above = ModelPanel.PointToScreen(new Point()).Y < Card.PointToScreen(new Point()).Y;
            MenuTip.VerticalAlignment = above ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            MenuTip.RenderTransform = above ? Transform.Identity : new RotateTransform(180);
            double scale = VisualTreeHelper.GetDpi(ModelPanel).DpiScaleX;
            var center = ModelButton.PointToScreen(new Point(ModelButton.ActualWidth / 2, 0));
            double x = (center.X - ModelPanel.PointToScreen(new Point()).X) / scale;
            MenuTip.Margin = new Thickness(Math.Clamp(x - 8, 26, Math.Max(26, ModelPanel.ActualWidth - 42)),
                above ? 0 : 4, 0, above ? 4 : 0);
        };
        Card.PreviewMouseDown += (_, _) =>
        {
            if (!ModelButton.IsMouseOver) CloseMenus();
        };
        ModelButton.Click += (_, _) =>
        {
            if (CloseMenus() || !Card.IsVisible) return;
            ModelChevron.RenderTransform = new RotateTransform(180);
            ModelPopup.IsOpen = true;
        };
        SettingsButton.Click += (_, _) =>
        {
            CloseMenus();
            SettingsRequested?.Invoke(null);
        };
        SettingsButton.MouseEnter += (_, _) => HideBranches();
        DeepSeekButton.Click += (_, _) => SelectEngine(false);
        CodexButton.Click += (_, _) => SelectEngine(true);
        BindBranch(EngineButton, EnginePopup);
        BindBranch(ChoiceButton, ChoicePopup);
        BindBranch(ThinkingButton, EffortPopup);
        hoverTimer.Tick += (_, _) =>
        {
            hoverTimer.Stop();
            if (pendingBranch is { IsMouseOver: true } button) OpenBranch(button);
        };
    }

    private void BindBranch(Button button, Popup menu)
    {
        menu.CustomPopupPlacementCallback = (popup, target, _) => PlaceBranch(button, popup, target);
        button.Click += (_, _) => OpenBranch(button);
        button.MouseEnter += (_, _) =>
        {
            pendingBranch = button;
            hoverTimer.Stop();
            hoverTimer.Start();
        };
        button.MouseLeave += (_, _) =>
        {
            if (pendingBranch != button) return;
            hoverTimer.Stop();
            pendingBranch = null;
        };
    }

    // WPF tries both placements and chooses the one that fits the current display.
    // Keep the menu outside the translation window even when it needs to open below.
    private CustomPopupPlacement[] PlaceModels(Size popup, Size target, Point offset)
    {
        double scale = target.Width / Math.Max(1, Card.ActualWidth);
        double center = ModelButton.TranslatePoint(new Point(ModelButton.ActualWidth / 2, 0), Card).X;
        double x = Math.Max(0, center - 86) * scale;
        return [
            new(new Point(x, -popup.Height - 3 * scale), PopupPrimaryAxis.Horizontal),
            new(new Point(x, target.Height + 3 * scale), PopupPrimaryAxis.Horizontal)
        ];
    }

    private CustomPopupPlacement[] PlaceBranch(Button button, Size popup, Size target)
    {
        double scale = target.Width / Math.Max(1, button.ActualWidth);
        // 12 DIP of shadow and 7 DIP of surface padding/border. Match the
        // first row at the top and grow long lists away from the translation.
        double y = button == EngineButton || MenuTip.VerticalAlignment == VerticalAlignment.Top
            ? -19 * scale : target.Height - popup.Height + 19 * scale;
        return [
            new(new Point(target.Width + scale, y), PopupPrimaryAxis.Vertical),
            new(new Point(-popup.Width - scale, y), PopupPrimaryAxis.Vertical)
        ];
    }

    private void OpenBranch(Button button)
    {
        if (!ModelPopup.IsOpen || !button.IsEnabled) return;
        var menu = button == EngineButton ? EnginePopup : button == ChoiceButton ? ChoicePopup : EffortPopup;
        if (menu.IsOpen) return;
        HideBranches();
        button.SetResourceReference(BackgroundProperty, "Hover");
        menu.IsOpen = true;
        if (menu == ChoicePopup)
        {
            ModelScroll.ScrollToTop();
            foreach (Button option in ModelOptions.Children)
                if (Equals(option.Tag, model)) { option.BringIntoView(); break; }
        }
    }

    private void HideBranches()
    {
        hoverTimer.Stop();
        pendingBranch = null;
        EnginePopup.IsOpen = false;
        ChoicePopup.IsOpen = false;
        EffortPopup.IsOpen = false;
        EngineButton.ClearValue(BackgroundProperty);
        ChoiceButton.ClearValue(BackgroundProperty);
        ThinkingButton.ClearValue(BackgroundProperty);
    }

    internal bool AnyMenuOpen => ModelPopup.IsOpen || EnginePopup.IsOpen || ChoicePopup.IsOpen || EffortPopup.IsOpen;

    internal bool CloseMenus()
    {
        bool open = AnyMenuOpen;
        HideBranches();
        ModelPopup.IsOpen = false;
        ModelChevron.RenderTransform = Transform.Identity;
        return open;
    }

    private Button Choice(object tag, string label, bool selected)
    {
        var item = new Button
        {
            Content = label, Tag = tag, Style = (Style)FindResource("ModelOption")
        };
        AutomationProperties.SetName(item, label);
        AutomationProperties.SetItemStatus(item, selected ? "已选中" : "");
        if (tag is ThinkingLevel level)
        {
            if (selected) item.SetResourceReference(BackgroundProperty, "Hover");
            if (ModelNames.IsCodexId(model))
            {
                string name = ModelNames.EffortName(level);
                string english = level == ThinkingLevel.XHigh ? "Extra High" : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name);
                AutomationProperties.SetHelpText(item, english == label ? "" : english);
                item.Style = (Style)FindResource("MenuRow");
                item.ContentTemplate = (DataTemplate)FindResource("CodexEffort");
            }
        }
        item.Click += SelectOption;
        return item;
    }

    internal void ApplyModels(string model, ThinkingLevel thinking, string[] models, bool configured, bool cloudContext = false)
    {
        // Each model list belongs to one engine. Never expose models from a
        // different provider if a refresh races a change of engine.
        HideBranches();
        bool codex = ModelNames.IsCodexId(model) ||
            (!ModelNames.IsCloudId(model) && models.Length > 0 && ModelNames.IsCodexId(models[0]));
        bool selected = configured && (ModelNames.IsCodexId(model) || ModelNames.IsCloudId(model)) &&
            Array.IndexOf(models, model) >= 0;
        this.model = selected ? model : "";
        ThinkingLevel[] levels = selected ? ModelNames.Levels(model) : [];
        this.thinking = Array.IndexOf(levels, thinking) >= 0 ? thinking : ModelNames.DefaultLevel(this.model);
        this.configured = configured;
        EngineLabel.Text = !configured ? "未选择" : codex ? "Codex" : "DeepSeek";
        EngineLogo.Visibility = configured ? Visibility.Visible : Visibility.Collapsed;
        EngineLogo.Source = (ImageSource)FindResource(codex ? "CodexIcon" : "DeepSeekIcon");
        EngineLogo.Width = EngineLogo.Height = codex ? 24 : 19;
        ChoiceLabel.Text = ModelNames.Full(this.model);
        LevelLabel.Text = levels.Length > 0 ? ModelNames.LevelLabel(this.thinking, this.model) : "—";
        AutomationProperties.SetItemStatus(DeepSeekButton, configured && !codex ? "已选中" : "");
        AutomationProperties.SetItemStatus(CodexButton, configured && codex ? "已选中" : "");
        AutomationProperties.SetItemStatus(EngineButton, EngineLabel.Text);
        AutomationProperties.SetItemStatus(ChoiceButton, ChoiceLabel.Text);
        AutomationProperties.SetItemStatus(ThinkingButton, LevelLabel.Text);
        ModelButton.ToolTip = selected ? $"{ChoiceLabel.Text} · 思考强度 {LevelLabel.Text}" : "配置或选择翻译模型";
        AutomationProperties.SetName(ModelButton, "切换翻译模型");
        AutomationProperties.SetItemStatus(ModelButton, ModelButton.ToolTip.ToString());
        string source = cloudContext && selected ? "选区及短词所在句片段" : "选区";
        string billing = codex ? "消耗 Codex 额度" : "按量计费";
        AutomationProperties.SetHelpText(Chip, selected ? $"发送{source}到 {ChoiceLabel.Text} 翻译，{billing}"
            : configured ? "请先选择翻译模型" : "请先配置翻译引擎");

        ModelOptions.Children.Clear();
        LevelOptions.Children.Clear();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (configured)
        {
            foreach (string id in models)
            {
                if (!(codex ? ModelNames.IsCodexId(id) : ModelNames.IsCloudId(id)) || !seen.Add(id)) continue;
                string name = ModelNames.Full(id);
                var item = Choice(id, name, id == this.model);
                if (name.Length > 22) item.ToolTip = name;
                ModelOptions.Children.Add(item);
            }
        }
        EffortSurface.Width = codex ? 176 : 128;
        foreach (var level in levels)
            LevelOptions.Children.Add(Choice(level, ModelNames.LevelLabel(level, model), level == this.thinking));
        ChoiceButton.IsEnabled = seen.Count > 0;
        ThinkingButton.IsEnabled = levels.Length > 0;
        ModelNotice.Text = "请在模型设置中刷新可用模型。";
        ModelNotice.Visibility = configured && seen.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SettingsButton.Visibility = seen.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SelectEngine(bool codex)
    {
        CloseMenus();
        if (model.Length == 0 || ModelNames.IsCodexId(model) != codex)
            EngineRequested?.Invoke(codex);
    }

    private void SelectOption(object sender, RoutedEventArgs e)
    {
        CloseMenus();
        if (!configured || sender is not Button item) return;
        if (item.Parent == ModelOptions && item.Tag is string id && id != model) ModelRequested?.Invoke(id, thinking);
        if (item.Parent == LevelOptions && item.Tag is ThinkingLevel level && level != thinking && model.Length > 0)
            ModelRequested?.Invoke(model, level);
    }

    private nint Filter(nint h, int msg, nint w, nint l, ref bool handled)
    {
        if (msg == 0x21) { handled = true; return 3; }
        return 0;
    }
    internal void BeginDrag(Point pointer, FrameworkElement? handle = null)
    {
        if (IsDragging || !IsPinned || hwnd == 0) return;
        if (heightTween != null)
        {
            FinishHeightFit();
            UpdateLayout(); // Discard the spare surface before sampling the new drag origin.
        }
        CloseMenus();
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var origin = PointToScreen(new Point());
        grab = new Pin(pointer, (pointer - origin) / scale);
        moved = false;
        capturedHandle = handle ?? (IsMini ? MiniDragHandle : DragHandle);
        if (capturedHandle.Parent == ResizeFrame || capturedHandle.Parent == MiniResizeFrame)
        {
            lastResize = default;
            resizeSurface = resizeTarget = new PixelRect((int)Math.Round(origin.X), (int)Math.Round(origin.Y),
                (int)Math.Round(ActualWidth * scale), (int)Math.Round(ActualHeight * scale));
            resize = new(Grid.GetColumn(capturedHandle) - 1, Grid.GetRow(capturedHandle) - 1,
                resizeSurface, ActiveCard.RenderSize, IsMini ? new Size(MiniCard.MinWidth, MiniCard.MinHeight) : new Size(312, Math.Max(150, Card.MinHeight)),
                scale, Screen.FromHandle(hwnd).WorkingArea);
        }
        if (capturedHandle.IsHitTestVisible) capturedHandle.CaptureMouse();
        DragChanged?.Invoke(true);
    }

    internal void MoveDrag(Point pointer)
    {
        if (grab is not { } start) return;
        if (resize is { } edge)
        {
            // WPF and raw input both report motion. Keep just the newest screen position.
            var change = pointer - start.Pointer;
            if (edge.X == 0) change.X = 0;
            if (edge.Y == 0) change.Y = 0;
            if (change == (pendingResize ?? lastResize)) return;
            if (pendingResize == null) CompositionTarget.Rendering += FlushResize;
            pendingResize = change;
            return;
        }
        if (!moved)
        {
            var delta = (pointer - start.Pointer) / VisualTreeHelper.GetDpi(this).DpiScaleX;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            moved = true;
            ActiveCard.ClearValue(MaxHeightProperty);
            if (IsMini) AnchorMini(false);
        }
        if (manualPosition?.Pointer == pointer) return;
        manualPosition = new Pin(pointer, start.Offset);
        Place();
    }

    private void FlushResize(object? sender, EventArgs args)
    {
        CompositionTarget.Rendering -= FlushResize;
        ApplyResize(final: false);
    }

    private void ApplyResize(bool final)
    {
        if (pendingResize is not { } delta || resize is not { } edge) return;
        pendingResize = null;
        if (delta == lastResize) return;
        lastResize = delta;
        var target = edge.Target(delta);
        if (target == resizeTarget || (edge.Y == 0 && target.Width == resizeTarget.Width)) return;
        resizeTarget = target;
        if (!moved)
        {
            moved = true;
            // During the gesture the visible card and its grips move together inside a
            // transparent surface. Reallocating the layered HWND on every pixel stalls WPF.
            SizeToContent = SizeToContent.Manual;
            OverlayContent.HorizontalAlignment = edge.X < 0 ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            OverlayContent.VerticalAlignment = edge.Y < 0 ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            ActiveCard.ClearValue(MaxHeightProperty);
            if (IsMini)
            {
                AnchorMini(false);
                MiniCard.MaxWidth = double.PositiveInfinity;
                MiniBody.MaxHeight = double.PositiveInfinity;
            }
            else ReadingArea.MaxHeight = double.PositiveInfinity;
            ActiveCard.Effect = null;
        }

        double width = Math.Max(edge.Minimum.Width, edge.Size.Width + (target.Width - edge.Window.Width) / edge.Scale);
        double height = edge.Size.Height + (target.Height - edge.Window.Height) / edge.Scale;
        var card = ActiveCard;
        if (card.Width != width) card.Width = width;
        if (edge.Y == 0 && CanFitHeight(width, height))
        {
            height = double.NaN;
            FitHeight(edge);
        }
        else
        {
            if (card.Height != height) card.Height = height;
            LayoutMini();
        }
        if (IsMini) preferredMini = new Size(width, height);
        else (preferredWidth, preferredHeight) = (width, height);
        if (!final || heightTween != null) SetResizeSurface(edge.Reserve(resizeSurface, resizeTarget));
    }

    // An explicit vertical resize can expose more than five lines. Keep that viewport
    // while it is full, but return to automatic height once widening leaves spare room.
    private bool CanFitHeight(double width, double height)
    {
        var card = ActiveCard;
        if (heightTween != null || double.IsNaN(card.Height)) return true;
        var border = card.BorderThickness;
        var inside = new Size(width - border.Left - border.Right, height - border.Top - border.Bottom);
        card.Child.Measure(inside);
        return card.Child.DesiredSize.Height < inside.Height - 1;
    }

    private double MiniPreviewHeight(double workHeight)
    {
        double line = TextBlock.GetLineHeight(IsMiniOriginal ? MiniOriginal : MiniOutput);
        return Math.Clamp(workHeight - 90, line, 5 * line);
    }

    private void FitHeight(ResizeStart edge)
    {
        var card = ActiveCard;
        double from = card.ActualHeight;
        double workHeight = edge.Area.Height / edge.Scale;
        // Keep the same bottom limit after releasing the pointer. The native work
        // area can end just below the card, even on a large monitor.
        double room = (edge.Area.Bottom - edge.Window.Top) / edge.Scale - card.Margin.Top - card.Margin.Bottom;
        card.MaxHeight = Math.Max(edge.Size.Height, room);
        card.Height = double.NaN;
        if (IsMini)
        {
            MiniBody.MaxHeight = MiniPreviewHeight(workHeight);
            LayoutMini();
        }
        else ReadingArea.MaxHeight = Math.Max(workHeight - 160, 90);

        // Let the real text controls measure once at the new width, including the
        // optional source, scrollbars and footer. Never estimate wraps by character count.
        card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double to = card.DesiredSize.Height - card.Margin.Top - card.Margin.Bottom;
        resizeTarget.Height = edge.Window.Height + (int)Math.Round((to - edge.Size.Height) * edge.Scale);
        if (Math.Abs(to - from) * edge.Scale < 1 || !SystemParameters.ClientAreaAnimation)
        {
            FinishHeightFit();
            return;
        }

        // A succession of widths with the same line count must not restart the easing.
        if (heightTween == null) CompositionTarget.Rendering += AnimateHeight;
        if (heightTween is not { } tween || Math.Abs(tween.To - to) * edge.Scale >= 1)
            heightTween = (from, to, Environment.TickCount64);
        // FlushResize may run after the animation callback in this same frame.
        // Reapply the current sample so continuous pointer input cannot stall it.
        AnimateHeight(null, EventArgs.Empty);
    }

    private void AnimateHeight(object? sender, EventArgs args)
    {
        if (heightTween is not { } step) return;
        double remaining = 1 - (Environment.TickCount64 - step.Start) / 220d;
        if (remaining <= 0) { FinishHeightFit(); return; }
        ActiveCard.Height = step.To + (step.From - step.To) * remaining * remaining * remaining;
    }

    private void FinishHeightFit()
    {
        if (heightTween == null) return;
        CompositionTarget.Rendering -= AnimateHeight;
        heightTween = null;
        ActiveCard.Height = double.NaN;
        if (!IsDragging) ReleaseResizeSurface();
    }

    private void SetResizeSurface(PixelRect bounds)
    {
        if (resizeSurface == bounds) return;
        const uint noActivateOrReorder = 0x0010 | 0x0004;
        if (Desktop.SetWindowPos(hwnd, 0, bounds.Left, bounds.Top, bounds.Width, bounds.Height, noActivateOrReorder))
            resizeSurface = bounds;
    }

    internal void ApplyCardSize(double width, double height, double workWidth, double workHeight)
    {
        Card.Width = Math.Clamp(workWidth - 36, 312, width);
        Card.Height = Math.Min(height, Math.Max(150, workHeight - 36));
        ReadingArea.MaxHeight = double.IsNaN(height)
            ? Math.Max(workHeight - 160, 90) : double.PositiveInfinity;
    }

    private void ApplyMiniSize(double workWidth, double workHeight)
    {
        // Keep content-driven sizing until the user resizes this view independently.
        var previous = (MiniCard.Width, MiniCard.Height, MiniCard.MaxWidth);
        if (preferredMini is { } size)
        {
            MiniCard.MaxWidth = double.PositiveInfinity;
            MiniBody.MaxHeight = double.IsNaN(size.Height) ? MiniPreviewHeight(workHeight) : double.PositiveInfinity;
            MiniCard.Width = Math.Min(size.Width, Math.Max(MiniCard.MinWidth, workWidth - 36));
            MiniCard.Height = Math.Min(size.Height, Math.Max(MiniCard.MinHeight, workHeight - 36));
        }
        else
        {
            MiniCard.Width = MiniCard.Height = double.NaN;
            MiniCard.MaxWidth = Math.Clamp(workWidth - 36, 160, 424);
            MiniBody.MaxHeight = MiniPreviewHeight(workHeight);
        }
        if (!previous.Equals((MiniCard.Width, MiniCard.Height, MiniCard.MaxWidth))) LayoutMini();
    }

    internal void EndDrag()
    {
        if (!IsDragging) return;
        if (pendingResize != null)
        {
            CompositionTarget.Rendering -= FlushResize;
            ApplyResize(final: true);
        }
        grab = null;
        if (resize != null && moved)
        {
            manualPosition = new Pin(new Point(resizeTarget.Left, resizeTarget.Top), default);
            // On a fast release, keep the spare surface until the last animated frame.
            if (heightTween == null) ReleaseResizeSurface();
        }
        else resize = null;
        if (capturedHandle?.IsMouseCaptured == true) capturedHandle.ReleaseMouseCapture();
        capturedHandle = null;
        DragChanged?.Invoke(false);
    }

    private void ReleaseResizeSurface()
    {
        SetResizeSurface(resizeTarget);
        OverlayContent.ClearValue(HorizontalAlignmentProperty);
        OverlayContent.ClearValue(VerticalAlignmentProperty);
        SizeToContent = SizeToContent.WidthAndHeight;
        ActiveCard.ClearValue(EffectProperty);
        resize = null;
    }
    internal void Offer(SelectionSnapshot snapshot, Point mouseUp, Overlay result)
    {
        Reset();
        current = snapshot;
        resultWindow = result;
        release = mouseUp;
        Card.Visibility = Visibility.Collapsed;
        Chip.Visibility = Visibility.Visible;
        var center = mouseUp;
        double scale = Desktop.Scale(center);
        Left = center.X / scale;
        Top = center.Y / scale;
        Show();
        UpdateLayout();
        Place();
    }
    // HWND positioning stays in physical coordinates even on mixed-DPI desktops.
    private void Place()
    {
        if ((current == null && manualPosition == null) || hwnd == 0 || !IsVisible || relocating) return;
        relocating = true;
        try
        {
            var a = miniAnchor?.Line ?? current?.Anchor ?? default;
            Point pin = miniAnchor == null && manualPosition is { } manual
                ? manual.Pointer : new Point(a.X + a.Width / 2, a.Y + a.Height / 2);
            var wa = Screen.FromPoint(new System.Drawing.Point((int)pin.X, (int)pin.Y)).WorkingArea;
            double scale = Desktop.Scale(pin);
            int width = (int)Math.Ceiling(ActualWidth * scale), height = (int)Math.Ceiling(ActualHeight * scale);
            int gap = (int)(6 * scale);
            double x, y;
            if (IsChip)
            {
                // The first WPF HWND can be wider than the visible button.
                double side = 40 * scale;
                x = release.X + gap;
                if (x + side > wa.Right) x = release.X - side - gap;
                y = a.Bottom + gap;
                if (y + height > wa.Bottom) y = a.Top - height - gap;
                if (resultWindow is { IsPinned: true } result)
                {
                    var card = new Rect(result.PointToScreen(new Point()),
                        result.PointToScreen(new Point(result.ActualWidth, result.ActualHeight)));
                    if (card.IntersectsWith(new Rect(x, y, side, side)))
                    {
                        // Prefer the other side of the line, then the nearest free edge of the card.
                        var alternate = a.Top - side - gap;
                        if (alternate >= wa.Top && !card.IntersectsWith(new Rect(x, alternate, side, side)))
                            y = alternate;
                        else if (card.Left - side - gap >= wa.Left &&
                            (x - card.Left < card.Right - x || card.Right + side + gap > wa.Right))
                            x = card.Left - side - gap;
                        else if (card.Right + side + gap <= wa.Right) x = card.Right + gap;
                        else if (card.Top - side - gap >= wa.Top) y = card.Top - side - gap;
                        else y = card.Bottom + gap;
                    }
                }
            }
            else
            {
                ApplyCardSize(preferredWidth, preferredHeight, wa.Width / scale, wa.Height / scale);
                ApplyMiniSize(wa.Width / scale, wa.Height / scale);
                ModelScroll.MaxHeight = Math.Clamp(wa.Height / scale - 150, 68, 304);
                if (miniAnchor is { } selection && MiniPlacement.Beside(selection.Bounds,
                    new Rect(wa.X, wa.Y, wa.Width, wa.Height), new Size(width, height), scale,
                    MiniCard.Margin.Left, selection.Line) is { } placement)
                {
                    x = placement.Origin.X;
                    y = placement.Origin.Y;
                    ShowMiniTip(placement);
                }
                else if (manualPosition is { } placed)
                {
                    var origin = placed.Pointer - placed.Offset * scale;
                    x = origin.X;
                    y = origin.Y;
                }
                else
                {
                    var bounds = current!.Bounds;
                    x = release.X - Math.Min(width * .62, 220 * scale);
                    y = bounds.Bottom;
                    if (y + height > wa.Bottom)
                    {
                        if (bounds.Top - height >= wa.Top) y = bounds.Top - height;
                        else if (bounds.Right + width < wa.Right) { x = bounds.Right; y = a.Top; }
                        else if (bounds.Left - width >= wa.Left) { x = bounds.Left - width; y = a.Top; }
                        else y = a.Bottom + height < wa.Bottom ? a.Bottom : a.Top - height;
                    }
                }
            }
            int left = Math.Clamp((int)x, wa.Left, Math.Max(wa.Left, wa.Right - width));
            int top = Math.Clamp((int)y, wa.Top, Math.Max(wa.Top, wa.Bottom - height));
            // Keep the topmost chip above a streaming card when its content changes size.
            Desktop.SetWindowPos(hwnd, (nint)(-1), left, top, 0, 0, IsChip ? 0x0011u : 0x0015u);
        }
        finally { relocating = false; }
    }
    internal void Begin(string text)
    {
        if (current == null && manualPosition == null) return;
        Prepare(text);
        ShowResult();
    }

    private void Prepare(string text)
    {
        FinishHeightFit();
        ActiveCard.ClearValue(MaxHeightProperty);
        CloseMenus();
        ShowMiniOriginal(false);
        Original.Text = text;
        Original.ScrollToHome();
        OriginalButton.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ShowOriginal(false);
        CopyButton.IsEnabled = false;
        ResetCopy();
        RetryButton.Content = "重试";
        RetryButton.Visibility = Visibility.Collapsed;
        AlternateButton.Visibility = Detail.Visibility = Visibility.Collapsed;
        Detail.Text = "";
        Output.Text = MiniOutput.Text = "";
        Output.Visibility = Visibility.Collapsed;
        Status(TranslationEngines.WaitingMessage);
        Chip.Visibility = Visibility.Collapsed;
        if (!IsMini) Card.Visibility = Visibility.Visible;
    }

    private void ShowResult()
    {
        if (!IsVisible) Show();
        Body.ScrollToTop();
        MiniOutput.ScrollToHome();
        UpdateLayout(); Place();
    }

    internal void TakeHome(Home home, SelectionTranslation active, Point? origin)
    {
        bool show = home.IsVisible;
        current = active.Source?.Snapshot;
        sourceWindowOrigin = WindowOrigin(current);
        AnchorMini(false);
        if (origin is { } previous) manualPosition = new Pin(previous, default);
        else if (show)
        {
            var center = home.PointToScreen(new Point(home.ActualWidth / 2, home.ActualHeight / 2));
            manualPosition = new Pin(center, new Vector(Card.Width / 2 + 18, 90));
        }

        MiniCard.Visibility = Visibility.Collapsed;
        string text = home.Entry.Text;
        Prepare(text);
        Append(home.Result.Text);
        if (home.HasResult)
            Finish(new TranslationPlan(Detail: home.Detail.Text));
        else if (active.Submitted)
        {
            Status(home.Message.Text);
            Message.Foreground = home.Message.Foreground;
            if (!active.Busy && current?.Warning == null)
                RetryButton.Visibility = Visibility.Visible;
        }
        else if (!home.Entry.IsEnabled) Status("划词已暂停，请回到主界面恢复划词。");
        else if (string.IsNullOrWhiteSpace(text)) Status("选中英文后点击选区旁的 BIN 图标，或放大到主界面输入英文。");
        else
        {
            // A draft only leaves the machine after an explicit translation request.
            string? warning = Home.InputWarning(text);
            Status(warning ?? "点击「翻译」将原文发送给所选翻译引擎。");
            ShowOriginal(true);
            RetryButton.Content = "翻译";
            if (warning == null) RetryButton.Visibility = Visibility.Visible;
        }

        if (show)
        {
            home.Hide();
            ShowResult();
        }
    }

    internal void Status(string message)
    {
        Message.Text = message;
        Message.Foreground = (Brush)FindResource("Muted");
        Message.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
    internal void Append(string value)
    {
        if (value.Length == 0) return;
        if (Message.Visibility != Visibility.Collapsed) Message.Visibility = Visibility.Collapsed;
        if (Output.Visibility != Visibility.Visible) Output.Visibility = Visibility.Visible;
        // A Text binding replaces the entire mini document on every update.
        // Append the same delta to both so even a mid-stream switch is immediate.
        TranslationSelection.Append(Output, value);
        TranslationSelection.Append(MiniOutput, value);
    }

    internal void Finish(TranslationPlan plan)
    {
        TranslationSelection.Finish(Output, plan.Direct);
        TranslationSelection.Finish(MiniOutput, Output.Text);
        if (Output.Text.Length > 0) Output.Visibility = Visibility.Visible;
        Status("");
        CopyButton.IsEnabled = Output.Text.Length > 0;
        Detail.Text = plan.Detail;
        Detail.Visibility = plan.Detail.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        AlternateButton.Visibility = CopyButton.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
    }
    internal void Error(string message, bool retry = true)
    {
        // Restore the actionable retry/configuration controls on failure.
        ModeTransition.CancelFor(this);
        if (IsMini) SetMini(false);
        Status((Output.Text.Length > 0 ? "翻译未完成。" : "") + message);
        Message.Foreground = Brushes.SaddleBrown;
        CopyButton.IsEnabled = false;
        AlternateButton.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
    }
    internal void Reset()
    {
        ModeTransition.CancelFor(this);
        EndDrag();
        FinishHeightFit();
        ActiveCard.ClearValue(MaxHeightProperty);
        ShowMiniOriginal(false);
        resultWindow = null;
        AnchorMini(false);
        sourceWindowOrigin = null;
        manualPosition = null;
        preferredWidth = 488;
        preferredHeight = double.NaN;
        preferredMini = null;
        ApplyMiniSize(double.PositiveInfinity, double.PositiveInfinity);
        Card.Height = double.NaN;
        Card.Width = preferredWidth;
        ReadingArea.MaxHeight = double.PositiveInfinity;
        current = null;
        if (IsVisible) Hide();
        CloseMenus();
        MiniCard.Visibility = Card.Visibility = Visibility.Collapsed;
        ResetCopy();
        Original.Text = Output.Text = MiniOutput.Text = Message.Text = Detail.Text = "";
    }
}
