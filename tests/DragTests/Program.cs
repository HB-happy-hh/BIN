using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using QuickTranslate;

internal static class Program
{

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }
    [DllImport("kernel32")] private static extern uint GetCurrentThreadId();
    [DllImport("user32")] private static extern nint GetThreadDesktop(uint thread);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformation(nint desktop, int index, StringBuilder name, int size, out int needed);
    [DllImport("user32")] private static extern bool GetWindowRect(nint window, out Bounds bounds);
    [DllImport("user32")] private static extern nint GetActiveWindow();
    [DllImport("user32")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32")] private static extern nint SendMessageW(nint window, int message, nint wParam, nint lParam);
    private static int passed;

    [STAThread]
    private static int Main(string[] args)
    {
        var expected = new StringBuilder(128);
        if (args.Length != 1 || !args[0].StartsWith("QT_DRAGTEST_", StringComparison.Ordinal)
            || !Guid.TryParseExact(args[0]["QT_DRAGTEST_".Length..], "N", out _)
            || !GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, expected, 256, out _)
            || args[0] != expected.ToString())
        {
            Console.Error.WriteLine("Private desktop required. Use tests/DragTests/run.py.");
            return 2;
        }
        try
        {
            var app = new TestApplication();
            Exercise();
            Console.WriteLine($"PASS: {passed} drag checks on a private desktop.");
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        passed++;
    }

    private static Bounds Read(nint window)
    {
        if (!GetWindowRect(window, out var result)) throw new InvalidOperationException("Missing HWND");
        return result;
    }

    private static void Flush(Overlay overlay)
    {
        overlay.UpdateLayout();
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(60) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
        overlay.UpdateLayout();
    }

    private static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static bool CloseTo(Bounds a, Bounds b) =>
        Math.Abs(a.Left - b.Left) <= 2 && Math.Abs(a.Top - b.Top) <= 2;

    private static bool IsAbove(nint window, nint other)
    {
        // Only the test process has windows on this private desktop.
        for (var next = GetWindow(window, 2); next != 0; next = GetWindow(next, 2)) // GW_HWNDNEXT
            if (next == other) return true;
        return false;
    }

    private static void Exercise()
    {
        var source = new Window { Width = 550, Height = 400, ShowInTaskbar = false, Title = "Synthetic source" };
        var popup = new Overlay();
        var chip = new Overlay();
        string[] models = [ModelNames.Flash, ModelNames.Pro];
        popup.ApplyModels(ModelNames.Pro, ThinkingLevel.Off, models, true);
        chip.ApplyModels(ModelNames.Pro, ThinkingLevel.Off, models, true);
        source.Show();
        var sourceWindow = new WindowInteropHelper(source).Handle;
        var originalActive = GetActiveWindow();
        int activations = 0;
        popup.Activated += (_, _) => activations++;
        bool dismissed = false;
        popup.Dismiss += () => { dismissed = true; popup.Reset(); };
        int retranslations = 0, translations = 0, copies = 0;
        popup.AlternateRequested += () => retranslations++;
        popup.Translate += () => translations++;
        popup.CopyRequested += () => copies++;
        void CheckPending(string stage)
        {
            Check(!popup.AlternateButton.IsVisible && !popup.RetryButton.IsVisible && !popup.CopyButton.IsEnabled,
                $"Unexpected result actions during {stage}");
        }
        void CheckComplete(string stage)
        {
            Check(popup.AlternateButton.IsVisible && popup.AlternateButton.IsEnabled &&
                popup.AlternateLabel.Text == "重译" &&
                !popup.RetryButton.IsVisible && popup.CopyButton.IsEnabled, $"Invalid result actions after {stage}");
        }
        try
        {
            const string text = "The compiler uses a register for the loop counter.";
            var area = SystemParameters.WorkArea;
            double dpi = Desktop.Scale(new Point(60, 60));
            var marker = new Rect((area.X + area.Width * .36) * dpi, (area.Y + area.Height * .1) * dpi, 90, 20);
            var release = new Point(marker.Right, marker.Bottom);
            var selection = new SelectionSnapshot(sourceWindow, Environment.ProcessId, "fake", text, marker, marker, null, text);
            chip.Offer(selection, release, popup);
            Flush(chip);
            Check(chip.IsChip && !popup.IsVisible, "The new selection needs only its icon");
            chip.Reset();
            Check(!chip.IsVisible && !popup.IsVisible, "An unclicked icon must follow its source");
            chip.Offer(selection, release, popup);
            chip.BeginDrag(release);
            Check(!chip.IsDragging, "A translation icon must not act as a drag handle");
            Check(!popup.TryAccept(chip, selection with { Identity = "stale" }), "Accepted an unrelated selection");
            chip.Reset();
            Check(!popup.IsVisible && !popup.TryAccept(chip, selection), "A cleared selection was accepted");
            chip.Offer(selection, release, popup);
            Check(popup.TryAccept(chip, selection), "Could not confirm a matching selection");
            chip.Reset();
            Flush(popup);
            Check(!dismissed && popup.IsVisible && popup.IsPinned, "Source loss closed a loading translation");
            CheckPending("initial loading");
            var window = new WindowInteropHelper(popup).Handle;
            Check(Desktop.IsMine(window) && window != sourceWindow, "Unexpected test HWND");
            Check(popup.Topmost && (Desktop.GetStyle(window, -20) & 8) != 0, "Missing WS_EX_TOPMOST");
            Check(!popup.ShowActivated && (Desktop.GetStyle(window, -20) & 0x08000000) != 0, "Missing WS_EX_NOACTIVATE");
            Check(SendMessageW(window, 0x21, sourceWindow, 0x02010001) == 3, "Missing MA_NOACTIVATE");
            var handle = popup.FindName("DragHandle") as FrameworkElement
                ?? throw new InvalidOperationException("No DragHandle");
            Check(handle.IsVisible && handle.ActualWidth > 20, "Missing header target");
            int down = 0, move = 0, up = 0;
            handle.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((_, _) => down++), true);
            handle.AddHandler(UIElement.PreviewMouseMoveEvent, new MouseEventHandler((_, _) => move++), true);
            handle.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) => up++), true);
            void Send(int msg, Point pointer, int flags = 0)
            {
                var bounds = Read(window);
                int x = (int)Math.Round(pointer.X - bounds.Left), y = (int)Math.Round(pointer.Y - bounds.Top);
                SendMessageW(window, msg, flags, (x & 0xffff) | (y << 16));
                Flush(popup);
            }
            var before = Read(window);
            var start = handle.PointToScreen(new Point(handle.ActualWidth * .25, handle.ActualHeight / 2));
            var target = start + new Vector(76, 44);
            void Raise(RoutedEvent routed, FrameworkElement? element = null) =>
                (element ?? handle).RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount,
                    MouseButton.Left) { RoutedEvent = routed });
            int started = 0, stopped = 0;
            popup.DragChanged += dragging => { if (dragging) started++; else stopped++; };
            Send(0x200, start); // WM_MOUSEMOVE
            Send(0x201, start, 1); // WM_LBUTTONDOWN
            bool routedOnly = down == 0;
            if (routedOnly)
            {
                // USER32 does not update the hardware pointer for local SendMessage calls.
                // Use actual WPF header events and the same coordinate path as Raw Input.
                start = popup.PointToScreen(Mouse.GetPosition(popup));
                target = start + new Vector(76, 44);
                Raise(UIElement.PreviewMouseLeftButtonDownEvent);
            }
            bool captured = handle.IsMouseCaptured;
            Console.WriteLine($"Path={(routedOnly ? "routed + coordinate" : "local HWND")}, dragging={popup.IsDragging}, captured={captured}");
            if (routedOnly)
            {
                handle.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
                    { RoutedEvent = UIElement.PreviewMouseMoveEvent });
                popup.MoveDrag(target);
                popup.EndDrag();
                Flush(popup);
                Raise(UIElement.PreviewMouseLeftButtonUpEvent);
                Flush(popup);
            }
            else
            {
                Send(0x200, target, 1);
                Send(0x202, target); // WM_LBUTTONUP
            }
            var moved = Read(window);
            Console.WriteLine($"Routed down/move/up={down}/{move}/{up}, captured={captured}, actual delta={moved.Left - before.Left},{moved.Top - before.Top}");
            Check(down > 0 && move > 0 && up > 0, "Missing routed mouse events on the handle");
            Check(!handle.IsMouseCaptured, "Capture not released");
            Check(started == 1 && stopped == 1 && !popup.IsDragging, "Unbalanced drag events");
            Check(Math.Abs(moved.Left - before.Left - 76) <= 2 && Math.Abs(moved.Top - before.Top - 44) <= 2,
                "Displayed HWND did not move by the requested physical delta");
            Check(!dismissed && popup.IsVisible, "Unexpected dismissal");
            var next = selection with { Identity = "second", RawText = "Second paragraph.", PreparedText = "Second paragraph." };
            chip.Offer(next, release, popup);
            popup.Append("编译器使用寄存器");
            Flush(popup);
            Check(chip.IsChip && !dismissed && popup.Output.Text == "编译器使用寄存器", "New range interrupted streaming");
            Check(IsAbove(new WindowInteropHelper(chip).Handle, window), "Streaming card obscured the next icon");
            CheckPending("first partial output");
            Check(CloseTo(moved, Read(window)), "First output reset placement");
            popup.Append("保存循环计数器。\n这是第二行，用于增大窗口高度。");
            popup.Finish(new TranslationPlan(Detail: "计算机领域"));
            var other = new Window { ShowInTaskbar = false, Title = "Synthetic second window", WindowState = WindowState.Maximized };
            other.Show();
            chip.Reset();
            Flush(popup);
            Check(!dismissed && popup.IsVisible && !popup.IsActive && (Desktop.GetStyle(window, -20) & 8) != 0,
                "Translation lost topmost status over another window");
            Check(IsAbove(window, new WindowInteropHelper(other).Handle), "Second window covered the translation");
            other.Close();
            source.Activate();
            Flush(popup);
            CheckComplete("first translation");
            Check(CloseTo(moved, Read(window)), "Streaming completion reset placement");
            string previous = popup.Output.Text;
            var near = new Rect(moved.Left + 30, moved.Top - 20, 50, 20);
            next = next with { Anchor = near, Bounds = near };
            chip.Offer(next, new Point(near.Right, near.Bottom), popup);
            Flush(chip);
            var icon = Read(new WindowInteropHelper(chip).Handle);
            Check(icon.Right <= moved.Left || icon.Left >= moved.Right || icon.Bottom <= moved.Top || icon.Top >= moved.Bottom,
                "The next icon overlaps the old translation");
            Check(chip.IsChip && popup.IsPinned && popup.Output.Text == previous && popup.Original.Text == text &&
                popup.CopyButton.IsEnabled && CloseTo(moved, Read(window)), "Selecting B discarded A");
            Check(!popup.TryAccept(chip, null) && !popup.TryAccept(chip, selection) &&
                popup.Output.Text == previous && popup.IsPinned, "Failed verification replaced A");
            chip.Reset();
            Check(!chip.IsVisible && popup.Output.Text == previous && popup.CopyButton.IsEnabled, "Lost A after cancelling B");
            Click(popup.OriginalButton);
            Flush(popup);
            Check(popup.OriginalBox.IsVisible && CloseTo(moved, Read(window)), "Expand reset placement");
            Click(popup.OriginalButton);
            Flush(popup);
            Check(!popup.OriginalBox.IsVisible && CloseTo(moved, Read(window)), "Collapse reset placement");
            Check(retranslations == 0 && translations == 0 && copies == 0, "Original toggle requested an action");
            Click(popup.AlternateButton);
            Flush(popup);
            Check(retranslations == 1 && translations == 0 && copies == 0 && !dismissed &&
                !popup.OriginalBox.IsVisible && !popup.IsDragging, "Retranslate must emit only one AlternateRequested");
            Check(CloseTo(moved, Read(window)), "Retranslate click reset placement");
            popup.Begin(text);
            Check(!popup.TryAccept(chip, null) && !popup.TryAccept(chip, selection with { RawText = "other" }),
                "A missing offer was accepted on retry");
            Flush(popup);
            Check(popup.IsVisible && popup.IsPinned && popup.Original.Text == text, "Retranslation lost the pinned source");
            CheckPending("retranslation loading");
            Check(CloseTo(moved, Read(window)), "Retranslation reset placement");
            popup.Append("重新翻译的文本。");
            Flush(popup);
            CheckPending("retranslation streaming");
            Check(CloseTo(moved, Read(window)), "Partial retranslation reset placement");
            popup.Finish(new TranslationPlan(Retry: true));
            Flush(popup);
            CheckComplete("retranslation");
            Check(CloseTo(moved, Read(window)), "Retranslated text reset placement");
            int hides = 0;
            popup.IsVisibleChanged += (_, _) => { if (!popup.IsVisible) hides++; };
            var third = next with { Identity = "third", RawText = "Third paragraph.", PreparedText = "Third paragraph." };
            chip.Offer(next, release, popup);
            chip.Offer(third, release, popup);
            Check(!popup.TryAccept(chip, next) && popup.Output.Text == "重新翻译的文本。", "A late B result replaced A");
            int clicks = 0;
            chip.Translate += () =>
            {
                clicks++;
                Check(popup.TryAccept(chip, third), "Valid C was rejected");
                chip.Reset();
            };
            Click(chip.Chip);
            Flush(popup);
            Check(clicks == 1 && !chip.IsVisible && hides == 0 && popup.IsPinned && popup.Output.Text == "" &&
                popup.Original.Text == third.RawText && CloseTo(moved, Read(window)), "Switching to C lost position or flashed");
            CheckPending("accepted C");
            popup.Append("第三段。");
            popup.Finish(new TranslationPlan());
            CheckComplete("new translation");
            Flush(popup);
            var full = Read(window);
            Click(popup.MiniButton);
            Flush(popup);
            var mini = Read(window);
            Check(popup.IsPinned && popup.IsMini && popup.MiniCard.IsVisible && !popup.Card.IsVisible &&
                popup.MiniDragHandle.IsVisible && popup.MiniOutput.Text=="第三段。" && popup.MiniCopyButton.IsEnabled,
                "mini view must keep the current translation");
            Check(mini.Bottom-mini.Top < full.Bottom-full.Top && mini.Right-mini.Left < full.Right-full.Left,
                "mini window must shrink in both dimensions");
            Click(popup.MiniCopyButton);
            Check(copies==1 && translations==0 && retranslations==1, "mini copy misrouted");
            Click(popup.ExpandButton);
            Flush(popup);
            Check(!popup.IsMini && popup.IsPinned && popup.Card.IsVisible && !popup.MiniCard.IsVisible &&
                popup.Output.Text=="第三段。" && popup.Original.Text==third.RawText &&
                CloseTo(full,Read(window)) && hides==0 && copies==1 && translations==0 && retranslations==1,
                "mode switch lost placement, source or result, or sent a new request");
            int changes = 0;
            popup.ModelRequested += (id, thinking) => {
                ++changes;
                popup.ApplyModels(id, thinking, models, true);
            };
            Click(popup.ModelButton);
            Flush(popup);
            Check(popup.ModelPopup.IsOpen && popup.Output.IsVisible && popup.CopyButton.IsVisible &&
                PresentationSource.FromVisual(popup.ModelPopup.Child) is HwndSource menu && menu.Handle!=window,
                "the model menu must have its own floating window and keep the result visible");
            var open = Read(window);
            Check(CloseTo(full,open) && full.Right==open.Right && full.Bottom==open.Bottom && !popup.IsDragging,
                "model menu moved or resized the overlay");
            int engines = 0;
            popup.EngineRequested += codex => { if (codex) engines++; };
            Click(popup.EngineButton);
            Flush(popup);
            Check(popup.EnginePopup.IsOpen && popup.CodexButton.IsVisible && !popup.ChoicePopup.IsOpen &&
                !popup.EffortPopup.IsOpen && changes==0, "engine branch should open without selecting a new provider");
            Click(popup.CodexButton);
            Flush(popup);
            Check(engines==1 && !popup.AnyMenuOpen && popup.EngineLabel.Text=="DeepSeek" &&
                popup.Output.Text=="第三段。" && popup.Original.Text==third.RawText && copies==1 &&
                translations==0 && retranslations==1 && changes==0, "unconfirmed Codex selection disturbed the current translation");
            Click(popup.ModelButton);
            Flush(popup);
            Click(popup.ChoiceButton);
            Flush(popup);
            Check(popup.ChoicePopup.IsOpen && popup.ChoicePopup.PlacementTarget == popup.ChoiceButton &&
                !popup.EnginePopup.IsOpen && !popup.EffortPopup.IsOpen, "model branch needs its own picker");
            Check(popup.ModelOptions.Children.Count == 2 &&
                popup.ModelOptions.Children[0] is ButtonBase { IsVisible: true, Tag: ModelNames.Flash } &&
                popup.ModelOptions.Children[1] is ButtonBase { IsVisible: true, Tag: ModelNames.Pro }, "unexpected model choices");
            Click((ButtonBase)popup.ModelOptions.Children[0]);
            Flush(popup);
            Check(changes == 1 && popup.ModelLabel.Text == "模型" && !popup.AnyMenuOpen &&
                popup.Output.Text=="第三段。" && popup.Original.Text==third.RawText && translations==0 &&
                retranslations==1 && popup.CopyButton.IsEnabled, "model change must retain the translation without submitting it");
            Click(popup.ModelButton);
            Flush(popup);
            Click(popup.ThinkingButton);
            Flush(popup);
            Check(changes==1 && popup.ModelPopup.IsOpen && popup.EffortPopup.IsOpen &&
                popup.LevelOptions.Children.Count==4 && popup.Output.IsVisible &&
                popup.LevelOptions.Children[2] is ButtonBase { IsVisible:true, Tag:ThinkingLevel.High },
                "thinking submenu missing or opened with side effects");
            Click((ButtonBase)popup.LevelOptions.Children[2]);
            Flush(popup);
            Check(changes == 2 && popup.LevelLabel.Text=="深度" && !popup.ModelPopup.IsOpen &&
                !popup.EffortPopup.IsOpen && CloseTo(moved, Read(window)), "thinking level change");
            Check(activations == 0 && originalActive == GetActiveWindow() && !popup.IsActive, "model controls stole focus");
            popup.ApplyModels(ModelNames.Flash, ThinkingLevel.Off, models, true);
            Click(popup.AlternateButton);
            Check(retranslations == 2 && translations == 0 && copies == 1, "Second retranslation misrouted");
            popup.Begin(text);
            popup.Append("中途中断的译文");
            popup.Error("连接中断");
            Flush(popup);
            Check(popup.RetryButton.IsVisible && popup.RetryButton.IsEnabled &&
                !popup.AlternateButton.IsVisible && !popup.CopyButton.IsEnabled, "Partial failure must offer retry only");
            Check(CloseTo(moved, Read(window)), "Failed retranslation reset placement");
            Click(popup.RetryButton);
            Check(translations == 1 && retranslations == 2 && copies == 1 && !dismissed, "Retry misrouted");
            popup.Begin(text);
            popup.Append(" \n ");
            popup.Finish(new TranslationPlan());
            Flush(popup);
            Check(!popup.AlternateButton.IsVisible && !popup.CopyButton.IsEnabled,
                "Blank output cannot be copied or retranslated");
            Check(activations == 0 && originalActive == GetActiveWindow() && !popup.IsActive, "Overlay stole focus");
            Click(popup.CloseButton);
            Flush(popup);
            Check(dismissed && !popup.IsVisible && !popup.IsPinned, "Close action failed");
            chip.Offer(selection, release, popup);
            Check(chip.IsChip && !popup.IsPinned, "Next selection inherited pin state");
            Check(popup.TryAccept(chip, selection), "Cannot open translation after close");
            chip.Reset();
            Flush(popup);
            CheckPending("new selection");
            Check(CloseTo(before, Read(window)), "Next selection inherited drag offset");
            Raise(UIElement.PreviewMouseLeftButtonDownEvent);
            Check(popup.IsDragging, "Header press did not arm dragging");
            Raise(UIElement.PreviewMouseLeftButtonUpEvent);
            Flush(popup);
            Check(!popup.IsDragging && !handle.IsMouseCaptured && CloseTo(before, Read(window)),
                "A header click should end dragging without changing the position");
            popup.BeginDrag(start);
            Check(popup.IsDragging, "Second drag failed");
            popup.MoveDrag(start + new Vector(1, 1));
            Flush(popup);
            Check(CloseTo(before, Read(window)), "Pointer jitter moved the window");
            popup.MoveDrag(new Point((area.Right - 1) * dpi, (area.Bottom - 1) * dpi));
            Flush(popup);
            var edge = Read(window);
            Check(edge.Right <= area.Right * dpi + 2 && edge.Bottom <= area.Bottom * dpi + 2,
                "A drag moved the overlay beyond the work area");
            // App.Dismiss clears the overlay this way when Escape is detected.
            popup.Reset();
            Flush(popup);
            Check(!popup.IsDragging && !handle.IsMouseCaptured && !popup.IsVisible, "Reset left capture or drag state");
            Check(started == 3 && stopped == 3, "Reset failed to notify the input monitor");
            Check(activations == 0 && originalActive == GetActiveWindow(), "Activation changed during reset");

            // Keep the existing no-activation checks above independent of explicit text selection.
            chip.Offer(selection, release, popup);
            Check(popup.TryAccept(chip, selection), "Could not open the long mini translation");
            chip.Reset();
            var paragraph = "网络请求暂时受限。\n" + new string('译', 300);
            popup.Append(paragraph);
            popup.Finish(new TranslationPlan());
            Click(popup.MiniButton);
            Flush(popup);
            var body = popup.MiniOutput;
            var footer = popup.MiniDragHandle;
            bool HitCenter(FrameworkElement element)
            {
                var center = element.TranslatePoint(new Point(element.ActualWidth / 2, element.ActualHeight / 2), popup);
                var hit = System.Windows.Media.VisualTreeHelper.HitTest(popup, center)?.VisualHit;
                return hit != null && (hit == element || element.IsAncestorOf(hit));
            }
            Check(body.IsReadOnly && body.Focusable && HitCenter(body) && !popup.IsActive,
                "Long mini text should allow selection without activating on show");
            Check(footer.TranslatePoint(new Point(), body).Y >= body.ActualHeight - 1 &&
                footer.ActualWidth > popup.MiniCard.ActualWidth / 2 && HitCenter(footer) &&
                HitCenter(popup.MiniCopyButton) && HitCenter(popup.ExpandButton),
                "Mini bottom drag target must not cover the text or either button");

            var initial = Read(window);
            int drags = started, priorCopies = copies;
            Raise(UIElement.PreviewMouseLeftButtonDownEvent, body);
            body.Select(2, 4);
            Raise(UIElement.PreviewMouseLeftButtonUpEvent, body);
            Flush(popup);
            // Query the command only. The private desktop still shares the user's clipboard.
            Check(body.SelectedText == "请求暂时" && ApplicationCommands.Copy.CanExecute(null, body) &&
                started == drags && !popup.IsDragging && CloseTo(initial, Read(window)) && copies == priorCopies,
                "Selecting a range must allow copying without moving the card or copying the whole result");

            var footerStart = popup.PointToScreen(Mouse.GetPosition(popup));
            Raise(UIElement.PreviewMouseLeftButtonDownEvent, footer);
            Check(popup.IsDragging && footer.IsMouseCaptured, "Mini footer did not capture the drag");
            popup.MoveDrag(footerStart + new Vector(40, 24));
            popup.EndDrag();
            Flush(popup);
            var shifted = Read(window);
            Check(Math.Abs(shifted.Left - initial.Left - 40) <= 2 && Math.Abs(shifted.Top - initial.Top - 24) <= 2 &&
                started == drags + 1 && stopped == started && !footer.IsMouseCaptured && popup.IsMini &&
                body.SelectedText == "请求暂时" && copies == priorCopies, "Mini drag lost the selection or triggered an action");
            Click(popup.MiniCopyButton);
            Click(popup.ExpandButton);
            Flush(popup);
            Check(copies == priorCopies + 1 && !popup.IsMini && popup.Output.Text == paragraph && started == drags + 1,
                "Mini footer buttons must not drag or modify the full translation");
        }
        finally
        {
            chip.Close();
            popup.Close();
            source.Close();
        }
    }
}
