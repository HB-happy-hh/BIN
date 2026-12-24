using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace QuickTranslate;

public partial class Home
{
    internal event Action<bool>? NativeSizingChanged;
    private bool resizingText;

    internal void PresentEditor(bool activate)
    {
        if (activate)
        {
            Activate();
            Entry.Focus();
        }

        // An overlay click does not activate BIN. Windows can keep another
        // app in front even when WPF reports this editor as active. HWND_TOP
        // alone cannot cross that foreground window in a background process.
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0 || Topmost || !IsVisible || WindowState == WindowState.Minimized) return;
        const uint keepBoundsAndFocus = 0x0013; // NOSIZE | NOMOVE | NOACTIVATE
        if (Desktop.GetForegroundWindow() == hwnd)
        {
            Desktop.SetWindowPos(hwnd, 0, 0, 0, 0, 0, keepBoundsAndFocus);
            return;
        }
        // Return immediately to the top of the ordinary window band. Never
        // pin the editor or take keyboard focus away from another application.
        if (Desktop.SetWindowPos(hwnd, -1, 0, 0, 0, 0, keepBoundsAndFocus))
            Desktop.SetWindowPos(hwnd, -2, 0, 0, 0, 0, keepBoundsAndFocus);
    }

    internal void SetTextResizing(bool active)
    {
        if (resizingText == active) return;
        resizingText = active;
        // Short entries are cheap to wrap and should track every pixel.
        EntryHost.SetResizing(active && Entry.Text.Length >= 256);
        ReplyHost.SetResizing(active && (Result.Text.Length >= 256 || translation?.Busy == true));
    }

    private void InitializeCaption()
    {
        MinimizeButton.Click += (_, _) => SystemCommands.MinimizeWindow(this);
        MaximizeButton.Click += (_, _) =>
        {
            if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
            else SystemCommands.MaximizeWindow(this);
        };
        CloseButton.Click += (_, _) => SystemCommands.CloseWindow(this);

        SourceInitialized += (_, _) =>
        {
            if (AllowsTransparency || WindowStyle == WindowStyle.None)
            {
                CaptionBar.Visibility = Visibility.Collapsed;
                return;
            }
            // All caption buttons are WPF controls. WindowChrome only handles moving and resizing.
            var chrome = new WindowChrome
            {
                // Let DWM frame the HWND instead of rebuilding a clipping region on every size change.
                GlassFrameThickness = new Thickness(1),
                ResizeBorderThickness = new Thickness(7),
                CornerRadius = new CornerRadius(0),
                UseAeroCaptionButtons = false
            };
            chrome.CaptionHeight = Math.Max(0, CaptionBar.Height - chrome.ResizeBorderThickness.Top);
            WindowChrome.SetWindowChrome(this, chrome);
            var hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(hwnd)?.AddHook(HandleChromeMessage);

            void UpdateCaption()
            {
                if (WindowState == WindowState.Minimized) return;
                bool maximized = WindowState == WindowState.Maximized;
                string label = maximized ? "还原" : "最大化";
                AutomationProperties.SetName(MaximizeButton, label);
                MaximizeButton.ToolTip = label;
                MaximizeGlyph.SetResourceReference(System.Windows.Shapes.Path.DataProperty, maximized ? "RestoreShape" : "MaximizeShape");
                // Only inset the part of the maximized resize frame outside this monitor's work area.
                var inset = new Thickness(0);
                if (maximized && Desktop.GetWindowRect(hwnd, out var rect))
                {
                    var work = System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea;
                    var dpi = VisualTreeHelper.GetDpi(this);
                    inset = new Thickness(
                        Math.Max(0, work.Left - rect.Left) / dpi.DpiScaleX,
                        Math.Max(0, work.Top - rect.Top) / dpi.DpiScaleY,
                        Math.Max(0, rect.Right - work.Right) / dpi.DpiScaleX,
                        Math.Max(0, rect.Bottom - work.Bottom) / dpi.DpiScaleY);
                }
                ChromeRoot.Margin = inset;
                chrome.CaptionHeight = Math.Max(0, CaptionBar.Height + inset.Top - chrome.ResizeBorderThickness.Top);
            }
            StateChanged += (_, _) => UpdateCaption();
            IsVisibleChanged += (_, _) => { if (!IsVisible) SetTextResizing(false); };
            DpiChanged += (_, _) => Dispatcher.InvokeAsync(UpdateCaption);
            ContentRendered += (_, _) => UpdateCaption();
        };
    }

    private nint HandleChromeMessage(nint hwnd, int message, nint wp, nint lp, ref bool handled)
    {
        if (message == 0x0214 && wp != 3 && wp != 6) // WM_SIZING, excluding top/bottom-only drags
            SetTextResizing(true);
        if (message == 0x0232) SetTextResizing(false);
        if (message is 0x0231 or 0x0232) // WM_ENTERSIZEMOVE / WM_EXITSIZEMOVE
            NativeSizingChanged?.Invoke(message == 0x0231);
        if (message != 0x0084 /* WM_NCHITTEST */ || !CaptionIcon.IsVisible) return 0;
        var point = CaptionIcon.PointFromScreen(new Point((short)lp, (short)(lp >> 16)));
        if (!new Rect(CaptionIcon.RenderSize).Contains(point)) return 0;
        handled = true;
        return 3; // HTSYSMENU preserves the native icon menu and double-click.
    }
}
