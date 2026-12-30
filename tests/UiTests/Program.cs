using QuickTranslate;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;

internal static partial class Program
{
    private static int passed;
    static void Check(bool ok,string msg){if(!ok)throw new Exception(msg);passed++;}
    static void Click(ButtonBase b)=>b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    static void Save(Window w,int width,int height,string file) =>
        RenderPreview((FrameworkElement)w.Content, width, height, file, w.Background);

    // Render detached popup content directly. Opening a real Popup here would
    // create another HWND on the user's desktop.
    static void SavePicker(Popup menu, string file) =>
        RenderPreview((FrameworkElement)menu.Child, 0, 0, file, Brushes.Transparent);

    static void RenderPreview(FrameworkElement grid, int width, int height, string file, Brush background, int scale = 1)
    {
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        if (width == 0 || height == 0)
        {
            // The test window has no HWND. Flush pending visibility changes before
            // measuring a previously collapsed picker at its new content height.
            grid.UpdateLayout();
            grid.InvalidateMeasure();
            grid.Measure(new Size(width == 0 ? double.PositiveInfinity : width, double.PositiveInfinity));
            if (width == 0) width=(int)Math.Ceiling(grid.DesiredSize.Width);
            if (height == 0) height=(int)Math.Ceiling(grid.DesiredSize.Height);
        }
        grid.Measure(new Size(width,height));
        grid.Arrange(new Rect(0,0,width,height));
        grid.UpdateLayout();
        var render=new RenderTargetBitmap(width * scale,height * scale,96 * scale,96 * scale,PixelFormats.Pbgra32);
        var backdrop = new DrawingVisual();
        using (var dc=backdrop.RenderOpen())
            dc.DrawRectangle(background,null,new Rect(0,0,width,height));
        render.Render(backdrop);
        // Preserve the actual device-independent dimensions and the shadow margins.
        render.Render(grid);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(render));
        Directory.CreateDirectory("artifacts/modes");
        using var s=File.Create(Path.Combine("artifacts/modes",file));
        png.Save(s);
    }
    static void CheckResize()
    {
        var popup = new Overlay();
        popup.Chip.Visibility = Visibility.Collapsed;
        popup.Card.Visibility = Visibility.Visible;
        popup.Append(string.Join("\n", System.Linq.Enumerable.Range(1, 14)));
        popup.Finish(new TranslationPlan());
        popup.ApplyCardSize(488, double.NaN, 1200, 900);
        Save(popup,0,0,"resize-before.png");
        double initial = popup.Body.ViewportHeight;
        Check(initial <= 315 && popup.Body.ScrollableHeight > 0, "long translation starts scrollable");
        var root = (FrameworkElement)popup.Content;
        Check(VisualTreeHelper.HitTest(root,new Point(root.ActualWidth / 2, root.ActualHeight - 18))?.VisualHit
            is Border edge && edge.Cursor == System.Windows.Input.Cursors.SizeNS, "bottom resize target");
        popup.ApplyCardSize(488, 620, 1200, 900);
        Save(popup,0,0,"resize-after.png");
        Check(popup.Body.ViewportHeight > initial + 140 && popup.Body.ScrollableHeight == 0,
            "pulling down should reveal remaining text");
        Check(popup.Actions.TranslatePoint(new Point(),popup.Card).Y > 555, "footer follows bottom edge");
        Click(popup.MiniButton);
        Save(popup,0,0,"resize-mini.png");
        Check(popup.ResizeFrame.Visibility == Visibility.Collapsed && popup.MiniResizeFrame.Visibility == Visibility.Visible &&
            root.ActualHeight < 300, "mini must have independent size and grips");
        Click(popup.ExpandButton);
        popup.ApplyCardSize(350, 190, 1200, 900);
        Save(popup,0,0,"resize-small.png");
        // At 125% scale, 350 DIP is 437.5 device pixels. WPF rounds the
        // rendered size, but the requested logical size must remain unchanged.
        double scale = VisualTreeHelper.GetDpi(popup.Card).DpiScaleX;
        Check(popup.Body.ScrollableHeight > 0 && popup.Card.Width == 350 &&
            Math.Abs(popup.Card.ActualWidth - 350) * scale <= .5001 && popup.CopyButton.ActualWidth > 40,
            $"shrinking restores scrolling and keeps controls (width {popup.Card.ActualWidth} at {scale}x, " +
            $"scroll range {popup.Body.ScrollableHeight}, copy width {popup.CopyButton.ActualWidth})");
        popup.Close();
    }
    static void CheckDisplayModes()
    {
        var popup=new Overlay();
        Check(popup.Chip.ToolTip == null, "unconfigured selection button should have no hover hint");
        popup.ApplyModels(ModelNames.Flash, ThinkingLevel.High, [ModelNames.Flash, ModelNames.Pro], true, cloudContext: true);
        Save(popup,0,0,"selection-chip.png");
        Check(popup.Chip.Content is System.Windows.Shapes.Path mark && mark.Data == popup.FindResource("BinWordmark") &&
            mark.ActualWidth > 0 && mark.ActualHeight > 0 && popup.Chip.ToolTip == null &&
            AutomationProperties.GetName(popup.Chip) == "翻译所选英文" &&
            AutomationProperties.GetHelpText(popup.Chip).Contains("短词所在句"),
            "selection button should show only the BIN logo and keep details accessible to screen readers");
        const string translation = "蒂博，这次你重置得太快了。";
        int copies=0, alternate=0, requests=0, homes=0;
        popup.CopyRequested += () => copies++;
        popup.AlternateRequested += () => alternate++;
        popup.Translate += () => requests++;
        popup.ModelRequested += (_,_) => requests++;
        popup.HomeRequested += () => homes++;
        popup.Card.Visibility=Visibility.Visible;
        popup.Chip.Visibility=Visibility.Collapsed;
        popup.Original.Text="Tibo, you reset too quickly this time.";
        popup.Append(translation);
        popup.Finish(new TranslationPlan(Direct:translation));
        Save(popup,524,0,"popup-automatic.png");
        var family = popup.Output.FontFamily;
        Check(family.Source.StartsWith("Noto Sans SC", StringComparison.Ordinal) &&
            popup.Output.FontWeight == FontWeights.Medium && popup.Output.FontSize == 18 && TextBlock.GetLineHeight(popup.Output) == 27 &&
            popup.Output.FontSize > popup.Original.FontSize && popup.Original.FontWeight == FontWeights.Normal &&
            popup.Original.FontFamily.Equals(family), "translation and source typography");
        using var engines = new TranslationEngines(
            new ApiKeyStore(Path.Combine(AppContext.BaseDirectory,Guid.NewGuid()+".test-key")), new DeepSeekClient(new SampleApi()));
        var home = new Home(engines);
        try
        {
            home.Entry.Text = popup.Original.Text;
            home.Append(translation);
            home.Finish(new TranslationPlan());
            home.TranslateButton.Content = "重译";
            Save(home,550,600,"home-translation.png");
            Check(home.Result.FontFamily.Equals(family) && home.Result.FontWeight == popup.Output.FontWeight &&
                home.Result.FontSize == popup.Output.FontSize && TextBlock.GetLineHeight(home.Result) == TextBlock.GetLineHeight(popup.Output),
                "home and floating translation typography must match");
        }
        finally { home.ClosingApp = true; home.Close(); }
        Check(popup.ModelLabel.FontFamily.Equals(family) && popup.CopyLabel.FontFamily.Equals(family) &&
            popup.OriginalLabel.FontFamily.Equals(family) && popup.AlternateLabel.FontFamily.Equals(family),
            "floating toolbar and action fonts");
        Check(popup.Title=="BIN · 划词" && popup.LogoButton.ActualWidth >= 52 && popup.LogoButton.ActualHeight >= 28 &&
            popup.ModelLabel.Text=="模型" && popup.DragHandle.ActualWidth > 20,"BIN toolbar");
        var logo = (System.Windows.Shapes.Path)popup.LogoButton.Content;
        Check(logo.Data == popup.FindResource("BinWordmark") && Math.Abs(logo.ActualWidth - 32) < 1 &&
            Math.Abs(logo.ActualHeight - 14) < 1 && Math.Abs(logo.TranslatePoint(new Point(), popup.Output).X) < 2,
            "floating BIN mark should match the home size and align with the translation");
        foreach (var (button, label) in new[] { (popup.MiniButton, "切换到迷你模式"), (popup.MaximizeButton, "放大到主界面") })
        {
            Check(button.Content is System.Windows.Shapes.Path { Data: not null } &&
                button.ActualWidth >= 28 && button.ActualHeight >= 28, $"icon-only control: {label}");
            Check(button.ToolTip is ToolTip tip && Equals(tip.Content, label) &&
                AutomationProperties.GetName(button)==label && ToolTipService.GetIsEnabled(button) &&
                ToolTipService.GetInitialShowDelay(button)==450 && ToolTipService.GetBetweenShowDelay(button)==0,
                $"delayed accessible hint: {label}");
        }
        Check(!popup.IsMini && popup.Output.Text==translation && popup.CopyButton.IsEnabled &&
            popup.AlternateLabel.Text=="重译" && popup.CopyLabel.Text=="复制","normal result actions");
        Click(popup.MiniButton);
        Save(popup,0,0,"popup-mini.png");
        Check(popup.MiniOutput.FontFamily.Equals(family) && popup.MiniOutput.FontWeight==popup.Output.FontWeight &&
            popup.MiniOutput.FontSize == popup.Output.FontSize && TextBlock.GetLineHeight(popup.MiniOutput) == TextBlock.GetLineHeight(popup.Output),
            "mini and floating translation typography must match");
        Check(popup.IsMini && popup.Card.Visibility == Visibility.Collapsed &&
            popup.MiniCard.Visibility == Visibility.Visible && popup.MiniOutput.Text == translation &&
            popup.MiniCopyButton.IsEnabled && popup.ExpandButton.ActualWidth > 0, "compact result");
        Check(popup.MiniCard.ActualWidth < 488 && popup.MiniCard.ActualHeight < 50 &&
            DockPanel.GetDock(popup.MiniActions) == Dock.Right && popup.MiniDragHandle.ActualWidth >= 22,
            "short text should fit in a compact strip");
        Click(popup.MiniCopyButton);
        Check(copies==1 && requests==0 && alternate==0, "mini copy action");
        Click(popup.ExpandButton);
        Check(!popup.IsMini && popup.MiniCard.Visibility == Visibility.Collapsed &&
            popup.Card.Visibility == Visibility.Visible && popup.Output.Text == translation &&
            popup.Original.Text.StartsWith("Tibo") && popup.CopyButton.IsEnabled, "expand lost source or result");
        Click(popup.CopyButton);
        Check(copies==2 && requests==0 && alternate==0 && homes==0, "changing modes requested a translation");
        Click(popup.AlternateButton);
        Check(alternate==1 && requests==0, "one-shot action");
        Click(popup.LogoButton);
        Check(homes==1 && requests==0, "BIN wordmark must open home");
        Click(popup.MaximizeButton);
        Check(homes==2 && requests==0 && alternate==1, "maximize must only open home");
        Click(popup.MiniButton);
        popup.Reset();
        Check(popup.Detail.Text=="" && popup.Output.Text=="" && !popup.ModelPopup.IsOpen &&
            !popup.EffortPopup.IsOpen, "reset");
        Check(!popup.IsMini, "dismiss should reset the view");

        var stream = new Overlay();
        stream.Card.Visibility=Visibility.Visible;
        stream.Chip.Visibility=Visibility.Collapsed;
        stream.Translate += () => requests++;
        stream.AlternateRequested += () => alternate++;
        stream.ModelRequested += (_,_) => requests++;
        stream.Original.Text="The editor is inviting reviewers.";
        Click(stream.OriginalButton);
        stream.Append("编辑正在");
        Click(stream.MiniButton);
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        Check(stream.MiniOutput.Text=="编辑正在" && !stream.MiniCopyButton.IsEnabled, "unfinished stream in mini");
        stream.Append("邀请审稿人。");
        stream.Finish(new TranslationPlan());
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        Check(stream.MiniOutput.Text=="编辑正在邀请审稿人。" && stream.MiniCopyButton.IsEnabled, "stream completion in mini");
        stream.CopyFeedback("已复制");
        Click(stream.ExpandButton);
        Check(stream.Output.Text=="编辑正在邀请审稿人。" && stream.OriginalBox.Visibility==Visibility.Visible &&
            stream.CopyLabel.Text=="已复制" && requests==0 && alternate==1, "streaming round trip");
        Click(stream.MiniButton);
        stream.Append(new string('译', 900));
        Save(stream,0,0,"popup-mini-long.png");
        Check(stream.MiniOutput.ExtentHeight > stream.MiniOutput.ViewportHeight && stream.MiniCard.ActualHeight<=200 &&
            stream.MiniCard.ActualWidth<=424, "long mini translation must scroll within its size limit");
        stream.Error("连接中断");
        Check(!stream.IsMini && stream.RetryButton.Visibility==Visibility.Visible && !stream.CopyButton.IsEnabled,
            "interrupted mini translation should expose retry");
        stream.Reset();
    }

    static void CheckMiniReading()
    {
        var popup = new Overlay();
        popup.Chip.Visibility = Visibility.Collapsed;
        const string first = "当 Google 自动检测到来自您计算机网络的请求似乎违反了服务条款时，就会显示此页面。这些请求停止后，屏蔽很快就会解除。";
        const string more = "\n\n这些流量可能是由恶意软件、浏览器插件或发送自动请求的脚本产生的。如果您共享网络连接，请向网络管理员寻求帮助。";
        Click(popup.MiniButton);
        popup.Append(first);
        Save(popup,0,0,"mini-paragraph.png");
        var text = popup.MiniOutput;
        const string fragment = "违反了服务条款";
        text.Select(first.IndexOf(fragment, StringComparison.Ordinal), fragment.Length);
        popup.Append(more);
        popup.Finish(new TranslationPlan());
        Save(popup,0,0,"mini-reading.png");
        Check(text.SelectedText == fragment, "stream updates must keep the selected fragment");
        var footer = popup.MiniDragHandle;
        Point InCard(FrameworkElement element) => element.TranslatePoint(new Point(), popup.MiniCard);
        bool Hit(FrameworkElement element)
        {
            var p = element.TranslatePoint(new Point(element.ActualWidth / 2, element.ActualHeight / 2), popup.OverlayContent);
            var target = VisualTreeHelper.HitTest(popup.OverlayContent,p)?.VisualHit;
            return target != null && (target == element || element.IsAncestorOf(target));
        }
        Check(DockPanel.GetDock(popup.MiniActions) == Dock.Bottom && text.ActualWidth > popup.MiniCard.ActualWidth - 24 &&
            InCard(footer).Y >= InCard(text).Y + text.ActualHeight && footer.ActualWidth > popup.MiniCard.ActualWidth * .7 &&
            InCard(popup.MiniCopyButton).X < InCard(popup.ExpandButton).X && popup.MiniRule.Visibility == Visibility.Visible &&
            popup.MiniDivider.Visibility == Visibility.Collapsed, "mini must reserve a full-width reading area above the right-aligned controls");
        Check(Hit(text) && Hit(footer) && Hit(popup.MiniCopyButton) && Hit(popup.ExpandButton) &&
            !footer.IsAncestorOf(text) && !footer.IsAncestorOf(popup.MiniCopyButton) && !footer.IsAncestorOf(popup.ExpandButton),
            "mini text, drag handle and actions need separate hit targets");
        Check(text.IsReadOnly && text.Focusable && text.SelectedText == fragment && ApplicationCommands.Copy.CanExecute(null, text) &&
            !ApplicationCommands.Cut.CanExecute(null, text) && popup.Output.Text == first + more,
            "native copy must accept the selected fragment without editing the original");
        var location = InCard(footer);
        text.ScrollToEnd();
        popup.OverlayContent.UpdateLayout();
        Check(text.VerticalOffset > 0 && InCard(footer) == location && text.SelectedText == fragment,
            "scrolling mini text should not move the actions or clear the selection");
        double position = text.VerticalOffset;
        int removed = 0;
        void TrackReplacement(object sender, TextChangedEventArgs e)
        {
            foreach (var change in e.Changes) removed += change.RemovedLength;
        }
        text.TextChanged += TrackReplacement;
        popup.Output.TextChanged += TrackReplacement;
        popup.Append("接下来，");
        popup.Append("请检查其他设备。");
        popup.OverlayContent.UpdateLayout();
        Check(removed == 0 && text.Text == popup.Output.Text && text.SelectedText == fragment &&
            Math.Abs(text.VerticalOffset - position) < 1,
            $"appending should keep the mini selection and reading position without replacing text, removed {removed} chars, scroll {position} -> {text.VerticalOffset}");
        popup.Reset();
        Check(text.Text == "" && popup.Output.Text == "", "reset should clear both translation buffers");
        popup.Close();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint SendMessageW(nint hwnd, int message, nint wp, nint lp);

    static void CheckSettingsAlongsideHome()
    {
        using var engines = new TranslationEngines(
            new ApiKeyStore(Path.Combine(AppContext.BaseDirectory,Guid.NewGuid()+".test-key")), new DeepSeekClient(new SampleApi()));
        var home = new Home(engines) { Opacity=0, ShowActivated=false, ShowInTaskbar=false,
            WindowStartupLocation=WindowStartupLocation.Manual, Left=-32000, Top=-32000 };
        try
        {
            home.Show();
            var panel = new DeepSeekSettings(engines, null) { Owner=home, Opacity=0, ShowActivated=false, IsHitTestVisible=false };
            panel.Show();
            var area = SystemParameters.WorkArea;
            home.Width = home.MinWidth;
            home.Height = home.MinHeight;
            home.Left = area.Left + 10;
            home.Top = area.Top + 10;
            var handle = new WindowInteropHelper(panel).Handle;
            var ownerHandle = new WindowInteropHelper(home).Handle;
            void Flush()
            {
                NextResizeFrame(home);
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            }
            Flush();
            panel.Width = 350;
            panel.Height = 345;
            Flush();
            home.Left += 20;
            home.Top += 18;
            Flush();
            Desktop.GetWindowRect(ownerHandle, out var main);
            Desktop.GetWindowRect(handle, out var frame);
            var scale = VisualTreeHelper.GetDpi(home).DpiScaleX;
            Check(Math.Abs(frame.Top - main.Top) <= 1 && (area.Width < 865 ||
                Math.Abs(frame.Left - main.Right - 7 * scale) < 2), "settings must follow owner");
            Check(Math.Abs(panel.ActualWidth - 350) < 2 && Math.Abs(panel.ActualHeight - 345) < 2,
                "moving home reset the settings size");

            int moves = 0;
            panel.LocationChanged += (_, _) => moves++;
            SendMessageW(ownerHandle, 0x0231, 0, 0); // WM_ENTERSIZEMOVE
            for (int i = 1; i <= 24; i++)
            {
                home.Width = home.MinWidth + i;
                home.Top = area.Top + 28 + i;
                home.UpdateLayout();
            }
            Check(moves == 0, "owner changes should not move settings synchronously");
            Flush();
            Desktop.GetWindowRect(ownerHandle, out main);
            Desktop.GetWindowRect(handle, out frame);
            Check(moves == 1 && Math.Abs(frame.Top - main.Top) <= 1 && (area.Width < 900 ||
                Math.Abs(frame.Left - main.Right - 7 * scale) < 2), "settings should follow once per frame");
            home.Top -= 11;
            home.Width = home.MinWidth;
            SendMessageW(ownerHandle, 0x0232, 0, 0); // WM_EXITSIZEMOVE
            Desktop.GetWindowRect(ownerHandle, out main);
            Desktop.GetWindowRect(handle, out frame);
            Check(moves == 2 && Math.Abs(frame.Top - main.Top) <= 1 && (area.Width < 865 ||
                Math.Abs(frame.Left - main.Right - 7 * scale) < 2), "settings missed the release position");
            Flush();
            Check(moves == 2, "a queued frame moved settings again after release");

            int l=frame.Left+3, r=frame.Right-3, t=frame.Top+3, b=frame.Bottom-3;
            int cx=(l+r)/2, cy=(t+b)/2;
            foreach (var (x,y,hit) in new[] { (l,cy,10),(r,cy,11),(cx,t,12),(l,t,13),
                (r,t,14),(cx,b,15),(l,b,16),(r,b,17) })
            {
                var actual = SendMessageW(handle, 0x84, 0, (y << 16) | (x & 0xffff));
                Check(actual == hit, $"settings resize hit {hit} returned {actual}");
            }
            home.Left = area.Right - home.Width - 10;
            Flush();
            Desktop.GetWindowRect(handle, out frame);
            Check(frame.Right <= area.Right * scale + 2 && (area.Width < 865 ||
                frame.Right <= home.Left * scale + 2), "settings should fit on the left near right edge");
            if (area.Width > home.ActualWidth + 2 * panel.ActualWidth + 50)
            {
                double boundary = area.Right - home.ActualWidth - panel.ActualWidth - 7;
                home.Left = boundary - 3;
                Flush();
                Desktop.GetWindowRect(handle, out frame);
                Check(frame.Right <= home.Left * scale + 2, "small movements should not flip settings to the right");
                home.Left = boundary - 22;
                Flush();
                Desktop.GetWindowRect(handle, out frame);
                Check(frame.Left >= (home.Left + home.ActualWidth) * scale - 2, "settings should return to the right");
            }
            home.Entry.Text="测试";
            Click(home.TranslateButton);
            Check(home.IsEnabled && home.Entry.IsEnabled && panel.IsVisible && home.Message.Text.Contains("英文"),
                "settings blocked the editor or translate action");
            Click(home.ClearButton);
            Check(home.Entry.Text=="" && panel.IsVisible, "clear should keep settings open");
            home.Left -= 2; // Closing must cancel the pending positioning operation.
            Click(panel.Done);
            home.Left -= 10;
            Flush();
            Check(!panel.IsVisible && !panel.Confirmed && home.IsVisible, "dismiss should only close settings");

            int requests = 0;
            home.SettingsRequested += _ =>
            {
                requests++;
                if (panel.IsVisible) return;
                panel = new DeepSeekSettings(engines, null) { Owner=home, Opacity=0, ShowActivated=false, IsHitTestVisible=false };
                panel.Show();
            };
            home.Entry.Text = "Keep this draft";
            Click(home.SettingsButton);
            Check(panel.IsVisible && requests == 1, "gear should open settings");
            Click(home.TranslateButton);
            Check(panel.IsVisible && requests == 2, "missing configuration should keep settings open");
            panel.KeyEntry.Password = "unsaved-test-key";
            Click(home.SettingsButton);
            Check(!panel.IsVisible && requests == 2 && !panel.Confirmed && panel.KeyEntry.Password.Length == 0,
                "second gear click should close settings without reactivating or confirming");
            Click(home.SettingsButton);
            Check(panel.IsVisible && requests == 3 && home.OwnedWindows.Count == 1, "gear should reopen one settings window");
            Click(home.SettingsButton);
            Flush();
            Check(home.OwnedWindows.Count == 0 && home.IsVisible && home.Entry.Text == "Keep this draft",
                "toggling settings must leave the editor intact");
        }
        finally { home.ClosingApp=true; home.Close(); }
    }

    static void CheckCaptionButtons()
    {
        using var engines = new TranslationEngines(
            new ApiKeyStore(Path.Combine(AppContext.BaseDirectory,Guid.NewGuid()+".test-key")), new DeepSeekClient(new SampleApi()));
        var home = new Home(engines);
        try
        {
            foreach (int width in new[] { 474, 550 })
            {
                Save(home,width,600,$"caption-{width}.png");
                var mark = (System.Windows.Shapes.Path)home.CaptionIcon.Child;
                var origin = mark.TranslatePoint(new Point(), home.CaptionBar);
                var editorLeft = home.EntryHost.TranslatePoint(new Point(), home.CaptionBar).X;
                Check(mark.Data == home.FindResource("BinWordmark") && Math.Abs(mark.ActualWidth - 32) < 1 &&
                    Math.Abs(mark.ActualHeight - 14) < 1 && Math.Abs(home.CaptionBar.ActualHeight - 34) < 1 &&
                    home.CaptionIcon.BorderThickness == new Thickness(0) &&
                    Math.Abs(origin.X - editorLeft) < 2 && Math.Abs(origin.Y * 2 + mark.ActualHeight - home.CaptionBar.ActualHeight) < 2,
                    $"expected a compact, unframed BIN mark aligned to the editor, got {mark.RenderSize} at {origin}");
                double left=home.FloatingButton.TranslatePoint(new Point(),home.CaptionBar).X;
                foreach (var (button,label) in new[] { (home.FloatingButton,"回到浮窗"),(home.MinimizeButton,"最小化"),
                    (home.MaximizeButton,"最大化"),(home.CloseButton,"关闭") })
                {
                    var p=button.TranslatePoint(new Point(),home.CaptionBar);
                    Check(AutomationProperties.GetName(button)==label && button.ActualWidth>=40 && button.ActualHeight>=26 &&
                        p.X>=left-1 && p.X+button.ActualWidth<=width+1 &&
                        System.Windows.Shell.WindowChrome.GetIsHitTestVisibleInChrome(button), "unreachable caption button " + label);
                    if (button!=home.FloatingButton)
                        Check(button.Content is System.Windows.Shapes.Path { Data: not null, Stroke: not null, ActualWidth: > 0 },
                            "invisible caption glyph " + label);
                    left=p.X+button.ActualWidth;
                }
            }
        }
        finally { home.ClosingApp=true; home.Close(); }
    }

    static void CheckEnginePicker()
    {
        const string first="codex:gpt-demo", second="codex:gpt-mini";
        ThinkingLevel[] levels=[ThinkingLevel.Low,ThinkingLevel.Medium,ThinkingLevel.High,ThinkingLevel.XHigh,ThinkingLevel.Max];
        ModelNames.SetCodexModels([
            new CodexModel(first,"GPT Demo",levels,ThinkingLevel.Medium,true),
            new CodexModel(second,"GPT Mini",[ThinkingLevel.Low],ThinkingLevel.Low,false)
        ]);
        var popup = new Overlay();
        int connections=0, modelChanges=0, requests=0;
        bool codex=false;
        string chosen="";
        ThinkingLevel effort=ThinkingLevel.Off;
        popup.EngineRequested+=useCodex=>{connections++;codex=useCodex;};
        popup.ModelRequested+=(id,value)=>{modelChanges++;chosen=id;effort=value;};
        popup.Translate+=()=>requests++;
        popup.AlternateRequested+=()=>requests++;
        try
        {
            Check(popup.EngineButton.IsEnabled && !popup.ChoiceButton.IsEnabled && !popup.ThinkingButton.IsEnabled &&
                popup.EngineLabel.Text=="未选择" && popup.SettingsButton.Visibility==Visibility.Visible,
                "a fresh install must be able to choose an engine without selecting a provider first");
            Click(popup.CodexButton);
            Check(connections==1 && codex && popup.EngineLabel.Text=="未选择" && requests==0,
                "Codex setup must be requested before enabling the provider");
            popup.Chip.Visibility=Visibility.Collapsed;
            popup.Card.Visibility=Visibility.Visible;
            popup.Original.Text="A sample.";
            popup.Append("示例。");
            popup.Finish(new TranslationPlan());
            popup.ApplyModels(ModelNames.Pro,ThinkingLevel.Off,[ModelNames.Pro],true);
            Click(popup.DeepSeekButton);
            Click(popup.CodexButton); // No confirmation or ApplyModels: simulate cancellation.
            Check(connections==2 && codex && popup.EngineLabel.Text=="DeepSeek" &&
                popup.ChoiceLabel.Text==ModelNames.Full(ModelNames.Pro) && popup.Output.Text=="示例。" &&
                popup.Original.Text=="A sample." && popup.CopyButton.IsEnabled && modelChanges==0 && requests==0,
                "cancelling an engine change must preserve input, translation and existing model");

            popup.ApplyModels(first,ThinkingLevel.Medium,[first,second,first,ModelNames.Pro],true);
            Check(popup.EngineLabel.Text=="Codex" && popup.EngineLogo.Source!=null &&
                popup.ChoiceLabel.Text=="GPT Demo" && popup.LevelLabel.Text=="中" &&
                popup.ChoiceButton.IsEnabled && popup.ThinkingButton.IsEnabled &&
                popup.ModelOptions.Children.Count==2 && popup.LevelOptions.Children.Count==levels.Length &&
                AutomationProperties.GetItemStatus(popup.CodexButton)=="已选中" &&
                AutomationProperties.GetItemStatus(popup.DeepSeekButton)=="",
                "Codex picker should show only the active provider's models and supported effort levels");
            SavePicker(popup.ModelPopup,"codex-menu.png");
            SavePicker(popup.EnginePopup,"codex-engine.png");
            SavePicker(popup.ChoicePopup,"codex-models.png");
            SavePicker(popup.EffortPopup,"codex-effort.png");
            var prior=(Button)popup.LevelOptions.Children[3];
            Click(popup.CodexButton);
            Click((Button)popup.ModelOptions.Children[0]);
            Click((Button)popup.LevelOptions.Children[1]);
            Check(connections==2 && modelChanges==0,"reselecting a current value must not change providers or request translation");
            Click(prior);
            Check(chosen==first && effort==ThinkingLevel.XHigh && modelChanges==1 &&
                AutomationProperties.GetHelpText(prior)=="Extra High", "Codex-specific effort choice");
            Click((Button)popup.ModelOptions.Children[1]);
            Check(chosen==second && modelChanges==2, "selecting a Codex model must only request the new model");
            popup.ApplyModels(second,ThinkingLevel.Low,[first,second],true);
            Click(prior);
            Click(popup.DeepSeekButton);
            Check(!codex && connections==3 && modelChanges==2 && popup.LevelOptions.Children.Count==1 &&
                popup.Output.Text=="示例。" && popup.AlternateButton.Visibility==Visibility.Visible && requests==0,
                "changing the engine or model must not reuse old menu choices, reset the result or retranslate");
        }
        finally { popup.Close(); ModelNames.SetCodexModels([]); }
    }

    // Exercise native placement and sizing without any desktop input, focus or capture.
    // This is separate from the private-desktop drag tests, which require mouse capture.
    static void CheckNativeMenus()
    {
        static Overlay TransparentWindow()
        {
            var o = new Overlay { Opacity=0, IsHitTestVisible=false, ShowActivated=false };
            foreach (var menu in new[] { o.ModelPopup, o.EnginePopup, o.ChoicePopup, o.EffortPopup })
            {
                menu.Child.Opacity=0;
                menu.Child.IsHitTestVisible=false;
            }
            return o;
        }
        static void Flush(Overlay w)
        {
            w.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            w.UpdateLayout();
        }
        static Rect Bounds(FrameworkElement e) =>
            new(e.PointToScreen(new Point()), e.PointToScreen(new Point(e.ActualWidth, e.ActualHeight)));
        var popup=TransparentWindow();
        var chip=TransparentWindow();
        using var service = new TranslationEngines(
            new ApiKeyStore(Path.Combine(AppContext.BaseDirectory,Guid.NewGuid()+".test-key")), new DeepSeekClient(new SampleApi()));
        var home = new Home(service)
        {
            WindowStyle=WindowStyle.None, AllowsTransparency=true, Opacity=0, IsHitTestVisible=false,
            ShowActivated=false, ShowInTaskbar=false, WindowStartupLocation=WindowStartupLocation.Manual,
            // Keep both hidden HWNDs on the primary monitor. The -32000 sentinel
            // can activate a newly created window when WPF moves across DPI domains.
            Left=SystemParameters.WorkArea.Left+12, Top=SystemParameters.WorkArea.Top+12
        };
        bool overlap=false;
        popup.IsVisibleChanged+=(_,_)=> overlap |= popup.IsVisible && home.IsVisible;
        home.IsVisibleChanged+=(_,_)=> overlap |= popup.IsVisible && home.IsVisible;
        void OpenHome()
        {
            new SelectionTranslation(popup).MoveTo(home);
            home.Show();
        }
        popup.HomeRequested+=OpenHome;
        home.FloatingRequested+=()=>home.MoveTo(popup);
        try
        {
            home.Show();
            Click(home.FloatingButton);
            Flush(popup);
            Check(popup.IsPinned && !home.IsVisible && !popup.IsMini && !overlap &&
                !popup.CopyButton.IsEnabled && !popup.IsActive && !popup.OriginalButton.IsVisible,
                $"empty home to floating view: pinned={popup.IsPinned}, home={home.IsVisible}, mini={popup.IsMini}, overlap={overlap}, copy={popup.CopyButton.IsEnabled}, active={popup.IsActive}, original={popup.OriginalButton.IsVisible}");
            var bottom = (FrameworkElement)popup.ResizeFrame.Children[6];
            var start = Bounds(popup);
            var initialCard = Bounds(popup.Card);
            var initialBody = Bounds(popup.Body);
            var pointer = Bounds(bottom).BottomRight;
            int changes = 0;
            void CountChanges(object sender, SizeChangedEventArgs args) => changes++;
            popup.Card.SizeChanged += CountChanges;
            popup.BeginDrag(pointer, bottom);
            for (int i = 1; i <= 80; i++) popup.MoveDrag(pointer + new Vector(0, i));
            Check(changes == 0, "pointer burst should not force synchronous layout");
            NextResizeFrame(popup);
            Flush(popup);
            Check(changes == 1 && Math.Abs(Bounds(popup.Card).Height - initialCard.Height - 80) <= 2 &&
                Math.Abs(Bounds(bottom).BottomRight.Y - pointer.Y - 80) <= 2 &&
                popup.Card.Effect == null && Math.Abs(Bounds(popup.Body).Height - initialBody.Height - 80) <= 2,
                $"resize during held drag: {changes} changes, {initialCard} to {Bounds(popup.Card)}");
            popup.MoveDrag(pointer + new Vector(0, 104));
            popup.EndDrag();
            Flush(popup);
            var resized = Bounds(popup);
            Check(Math.Abs(resized.Height - start.Height - 104) <= 2 && resized.Top == start.Top &&
                popup.SizeToContent == SizeToContent.WidthAndHeight && popup.Card.Effect != null &&
                !popup.IsDragging && !popup.IsActive, $"resize release must commit last pointer: {start} to {resized}");
            popup.Card.SizeChanged -= CountChanges;
            Click(popup.MaximizeButton);
            Flush(popup);
            popup.ApplyModels(ModelNames.Flash,ThinkingLevel.High,[ModelNames.Flash,ModelNames.Pro],true);
            var scale=Desktop.Scale(new Point(50,50));
            var area=SystemParameters.WorkArea;
            foreach(double height in new[]{0.04, 0.79})
            {
                var marker=new Rect((area.X+area.Width*.4)*scale,(area.Y+area.Height*height)*scale,90,18);
                var sample=new SelectionSnapshot(0,Environment.ProcessId,"test","A sample.",marker,marker,null,"A sample.");
                chip.Offer(sample,marker.BottomRight,popup);
                Check(home.IsVisible && !popup.TryAccept(chip,null,home) && home.IsVisible,
                    "unconfirmed selection hid the main window");
                Check(popup.TryAccept(chip,sample,home) && !home.IsVisible && popup.IsPinned,"accept test selection");
                chip.Reset();
                popup.Append("示例。");
                popup.Finish(new TranslationPlan());
                Flush(popup);
                var card=Bounds(popup.Card);
                var window=Bounds(popup);
                foreach (var button in new[] { popup.MiniButton, popup.MaximizeButton })
                {
                    var tip=(ToolTip)button.ToolTip;
                    tip.Opacity=0;
                    tip.IsHitTestVisible=false;
                    tip.PlacementTarget=button;
                    try
                    {
                        tip.IsOpen=true;
                        Flush(popup);
                        Check(tip.IsVisible && tip.ActualHeight > 0 &&
                            !Bounds(tip).IntersectsWith(Bounds(popup.Output)) &&
                            !popup.IsActive && Bounds(popup)==window, "hint moved, obscured or activated the result");
                    }
                    finally { tip.IsOpen=false; }
                    Flush(popup);
                    Check(!tip.IsOpen && popup.Output.Text=="示例。","hint dismissal changed the translation");
                }
                Click(popup.ModelButton);
                Flush(popup);
                Check(popup.ModelPopup.IsOpen && popup.ModelPopup.PlacementTarget==popup.Card &&
                    PresentationSource.FromVisual(popup.ModelPanel) is HwndSource menu &&
                    menu.Handle!=new WindowInteropHelper(popup).Handle,"model menu needs a separate HWND");
                var choices=Bounds(popup.PickerSurface);
                Check(!choices.IntersectsWith(card) && Bounds(popup)==window,"model menu moved or covers the translation");
                Click(popup.EngineButton);
                Flush(popup);
                Check(popup.EnginePopup.IsOpen && popup.EnginePopup.PlacementTarget==popup.EngineButton &&
                    !popup.ChoicePopup.IsOpen && !popup.EffortPopup.IsOpen && popup.CodexButton.IsVisible &&
                    !Bounds(popup.EngineOptions).IntersectsWith(choices),"engine submenu must open beside the first menu");
                Click(popup.ChoiceButton);
                Flush(popup);
                Check(popup.ChoicePopup.IsOpen && popup.ChoicePopup.PlacementTarget==popup.ChoiceButton &&
                    !popup.EnginePopup.IsOpen && !popup.EffortPopup.IsOpen && popup.ModelOptions.IsVisible &&
                    !Bounds(popup.ModelOptions).IntersectsWith(choices),"model submenu must replace the engine submenu");
                Click(popup.ThinkingButton);
                Flush(popup);
                Check(popup.EffortPopup.IsOpen && popup.EffortPopup.PlacementTarget==popup.ThinkingButton &&
                    !popup.EnginePopup.IsOpen && !popup.ChoicePopup.IsOpen &&
                    PresentationSource.FromVisual(popup.LevelOptions)!=PresentationSource.FromVisual(popup.ModelPanel),
                    "missing side menu or anchor");
                Check(!Bounds(popup.LevelOptions).IntersectsWith(choices) && !popup.IsActive && !chip.IsActive,
                    "level menu overlaps the choices or stole focus");
                Check(popup.CloseMenus() && !popup.AnyMenuOpen,
                    "both menus should dismiss together");
                Click(popup.MiniButton);
                Flush(popup);
                var mini=Bounds(popup);
                Check(mini.Width<window.Width && mini.Height<window.Height && popup.MiniOutput.Text=="示例。",
                    "mini mode should resize the actual window");
                Click(popup.ExpandButton);
                Flush(popup);
                Check(Bounds(popup)==window && popup.Output.Text=="示例。","restore actual window");
                if (height < 0.5) Click(popup.MaximizeButton);
                else { Click(popup.MiniButton); OpenHome(); }
                Flush(popup);
                Check(!overlap && !popup.IsVisible && !popup.IsMini && home.IsVisible &&
                    home.Entry.Text=="A sample." && home.Result.Text=="示例。" && home.HasResult,
                    "only home should remain after expanding the floating or mini view");
                Click(home.FloatingButton);
                Flush(popup);
                Check(!overlap && !home.IsVisible && popup.IsPinned && !popup.IsMini && !popup.IsActive &&
                    popup.Original.Text=="A sample." && popup.Output.Text=="示例。" && popup.CopyButton.IsEnabled,
                    "return must show the full non-activating floating view alone");
                if (height < 0.5)
                    Check(Bounds(popup).TopLeft==window.TopLeft, "return moved the floating window");
                Click(popup.MaximizeButton);
                Flush(popup);
                Check(!overlap && home.IsVisible && !popup.IsVisible && home.Result.Text=="示例。", "second expansion");
            }
        }
        finally { chip.Close(); popup.Close(); home.ClosingApp=true; home.Close(); }
    }

    static void CheckRestartHandoff()
    {
        string name = $@"Local\QuickTranslate.RestartTest.{Guid.NewGuid():N}";
        using var first = App.AcquireInstance(name, false);
        Check(first != null, "first BIN instance owns the desktop");
        using var ready = new ManualResetEventSlim();
        var next = Task.Run(() =>
        {
            using var duplicate = App.AcquireInstance(name, false);
            ready.Set();
            if (duplicate != null) { duplicate.ReleaseMutex(); return false; }
            using var replacement = App.AcquireInstance(name, true);
            if (replacement == null) return false;
            replacement.ReleaseMutex();
            return true;
        });
        try
        {
            Check(ready.Wait(3000), "normal duplicate should return immediately");
            Check(!next.Wait(100), "restart must wait while the old instance is active");
        }
        finally { first!.ReleaseMutex(); }
        Check(next.Wait(3000) && next.Result, "replacement did not acquire the released instance lock");
    }

    [STAThread]
    static void Main(string[] args)
    {
        if (Array.IndexOf(args, "--live-reload") >= 0 || Array.IndexOf(args, "--release-update") >= 0)
        {
            // Child side of the real anonymous-pipe test. Never start the product.
            bool Prepare(DesktopReload state) => Array.IndexOf(args, "--release-update") < 0 ||
                (Environment.GetEnvironmentVariable(ReleaseHandoff.CleanupVariable) == "test-receipt" &&
                 state.Home.Source.Contains("ready\ncommit", StringComparison.Ordinal));
            Environment.ExitCode = ReleaseHandoff.Receive(Prepare) == null ? 1 : 0;
            return;
        }
        var app=new TestApplication();
        if (Array.IndexOf(args, "--update-preview") >= 0)
        {
            CheckUpdateRow();
            CheckBackgroundUpdate();
            Console.WriteLine($"Update window checks passed: {passed}");
            app.Shutdown();
            return;
        }
        if (Array.IndexOf(args, "--expand-home") >= 0)
        {
            CheckExpandToHome();
            Console.WriteLine($"Expand checks passed: {passed}");
            app.Shutdown();
            return;
        }
        if (Array.IndexOf(args,"--width-fit") >= 0)
        {
            CheckWidthFit();
            Console.WriteLine($"Width checks passed: {passed}");
            app.Shutdown();
            return;
        }
        CheckRestartHandoff();
        CheckResize();
        CheckSelectionColors();
        CheckFloatingReading();
        CheckCaptionButtons();
        CheckSettingsAlongsideHome();
        CheckHomeResize();
        CheckHomeCopy();
        CheckCloudControls();
        CheckDisplayModes();
        CheckEnginePicker();
        CheckMiniReading();
        CheckMiniPlacement();
        CheckSelectionTransfer();
        CheckTranslationCompletion();
        CheckStreamingBursts();
        CheckLiveXaml();
        CheckWindowReload();
        CheckDesktopShortcut();
        CheckUpdateRow();
        CheckBackgroundUpdate();
        CheckReleaseHandoff();
        if (Array.IndexOf(args,"--native-menus")>=0)
        {
            // Run the no-activation assertions before tests that explicitly focus owned windows.
            CheckNativeMenus();
            CheckExpandToHome();
            CheckSettingsFold();
            CheckSelectionWithSettings();
            CheckMiniAnchoring();
            CheckSettingsMenus();
            CheckContinuousResize();
            CheckWidthFit();
            CheckFoldModes();
        }
        Console.WriteLine($"UI checks passed: {passed}. No visible desktop UI or mouse input.");
        app.Shutdown();
    }
}
