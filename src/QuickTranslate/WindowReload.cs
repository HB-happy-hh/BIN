using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace QuickTranslate;

// Only view state goes across the local update boundary. No UIA handles,
// credentials, surrounding text, in-flight requests or WPF objects.
internal sealed record HomeReload(
    bool Visible, bool Active, WindowState State, string? Focus,
    double? Left, double? Top, double Width, double Height, double SourceWeight, double ReplyWeight,
    double? FloatingX, double? FloatingY, int SelectionStart, int SelectionLength,
    double SourceOffset, double ReplyOffset, string Source, string Result, string Message,
    string Detail, bool HasResult, string Action, TranslationReload? Translation);

internal sealed record OverlayReload(
    double X, double Y, double Width, double? Height, double? MiniWidth, double? MiniHeight,
    bool Mini, bool OriginalOpen, double BodyOffset, double MiniOffset, string Original, string Output,
    string Message, string Detail, bool HasResult, string? Retry, bool Error);

public partial class Home
{
    internal bool ReloadBusy => translation?.Busy == true || PaneDivider.IsDragging || resizingText;

    private (RowDefinition Source, RowDefinition Reply) DividerRows()
    {
        var rows = ((Grid)PaneDivider.Parent).RowDefinitions;
        int row = Grid.GetRow(PaneDivider);
        return (rows[row - 1], rows[row + 1]);
    }

    internal HomeReload CaptureReload()
    {
        var (source, reply) = DividerRows();
        var bounds = RestoreBounds;
        // A tray-only launch has no HWND yet, and Left/Top can be NaN.
        if (bounds.IsEmpty) bounds = new Rect(Left, Top, Width, Height);
        return new(IsVisible, IsActive, WindowState, (FocusManager.GetFocusedElement(this) as FrameworkElement)?.Name,
            double.IsFinite(bounds.Left) ? bounds.Left : null, double.IsFinite(bounds.Top) ? bounds.Top : null,
            bounds.Width, bounds.Height, source.Height.Value, reply.Height.Value, floatingOrigin?.X, floatingOrigin?.Y,
            Entry.SelectionStart, Entry.SelectionLength, Entry.VerticalOffset, ReplyScroller.VerticalOffset,
            Entry.Text, Result.Text, Message.Text, Detail.Text, HasResult, (string)TranslateButton.Content,
            translation?.CaptureReload());
    }

    internal void RestoreReload(HomeReload state)
    {
        if (state.Left is double x && state.Top is double y)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = x;
            Top = y;
        }
        Width = state.Width;
        Height = state.Height;
        WindowState = state.State;
        var (source, reply) = DividerRows();
        source.Height = new GridLength(state.SourceWeight, GridUnitType.Star);
        reply.Height = new GridLength(state.ReplyWeight, GridUnitType.Star);
        if (state.FloatingX is double fx && state.FloatingY is double fy) floatingOrigin = new Point(fx, fy);

        // TextChanged resets the previous result and the replay cache.
        Entry.Text = state.Source;
        Entry.Select(state.SelectionStart, state.SelectionLength);
        translation = state.Translation is { } job ? new SelectionTranslation(this, job) : null;
        Result.Text = state.Result;
        Message.Text = state.Message;
        Detail.Text = state.Detail;
        HasResult = state.HasResult;
        TranslateButton.Content = state.Action;
        if (!state.Visible) return;

        ShowActivated = state.Active && state.State != WindowState.Minimized;
        Show();
        if (ShowActivated && state.Focus is { Length: > 0 } name && FindName(name) is UIElement focused)
            focused.Focus();
        UpdateLayout();
        Entry.ScrollToVerticalOffset(state.SourceOffset);
        ReplyScroller.ScrollToVerticalOffset(state.ReplyOffset);
    }
}

public partial class Overlay
{
    internal OverlayReload CaptureReload()
    {
        var origin = PointToScreen(default);
        return new(origin.X, origin.Y, preferredWidth, double.IsFinite(preferredHeight) ? preferredHeight : null,
            preferredMini?.Width, preferredMini is { } size && double.IsFinite(size.Height) ? size.Height : null,
            IsMini, OriginalBox.Visibility == Visibility.Visible,
            Body.VerticalOffset, MiniOutput.VerticalOffset, Original.Text, Output.Text, Message.Text, Detail.Text,
            CopyButton.IsEnabled, RetryButton.Visibility == Visibility.Visible ? (string)RetryButton.Content : null,
            Message.Foreground == Brushes.SaddleBrown);
    }

    internal void RestoreReload(OverlayReload state, bool show = true)
    {
        // Reuse the last physical position without reading the old selection.
        manualPosition = new Pin(new Point(state.X, state.Y), default);
        preferredWidth = state.Width;
        preferredHeight = state.Height ?? double.NaN;
        preferredMini = state.MiniWidth is double w ? new Size(w, state.MiniHeight ?? double.NaN) : null;
        Prepare(state.Original);
        Append(state.Output);
        if (state.HasResult) Finish(new TranslationPlan(Detail: state.Detail));
        else
        {
            Status(state.Message);
            if (state.Error) Message.Foreground = Brushes.SaddleBrown;
            if (state.Retry is { } label)
            {
                RetryButton.Content = label;
                RetryButton.Visibility = Visibility.Visible;
            }
        }
        ShowOriginal(state.OriginalOpen);
        SetMini(state.Mini);
        if (!show) return;
        ShowResult();
        Body.ScrollToVerticalOffset(state.BodyOffset);
        MiniOutput.ScrollToVerticalOffset(state.MiniOffset);
    }
}
