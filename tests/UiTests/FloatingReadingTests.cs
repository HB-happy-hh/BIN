using QuickTranslate;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;

internal static partial class Program
{
    static void CheckSelectionColors()
    {
        var view = new Overlay();
        view.Chip.Visibility = Visibility.Collapsed;
        view.Card.Visibility = Visibility.Visible;
        view.Original.Text = "This page appears when Google automatically detects requests coming from your computer network which appear to be in violation of the Terms of Service. The block will expire shortly after those requests stop.";
        view.Append("如果 Google 自动检测到您的计算机网络发出的请求可能违反服务条款，就会显示此页面。这些请求停止后，系统很快就会解除限制。");
        view.Finish(new TranslationPlan());
        Click(view.OriginalButton);
        static void SwitchText(TextBox editor, string label)
        {
            var item = editor.ContextMenu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, label));
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        foreach (var editor in new[] { view.Output, view.Original, view.MiniOutput, view.MiniOriginal })
        {
            if (editor == view.MiniOutput) Click(view.MiniButton);
            if (editor == view.MiniOriginal) SwitchText(view.MiniOutput, "查看原文");
            editor.ApplyTemplate();
            // Exercise the active selection without taking keyboard focus from the desktop.
            var key = (DependencyPropertyKey)typeof(System.Windows.Controls.Primitives.TextBoxBase)
                .GetField("IsSelectionActivePropertyKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                .GetValue(null)!;
            editor.SetValue(key, true);
            editor.SelectAll();
            editor.UpdateLayout();
            Save(view,0,0,editor.Name+"-selected.png");
            Check(editor.IsReadOnly && editor.Focusable && editor.ActualHeight > 0 &&
                ApplicationCommands.Copy.CanExecute(null, editor) && !ApplicationCommands.Cut.CanExecute(null, editor),
                $"{editor.Name} must support native read-only selection and copy");
            Check(editor.IsSelectionActive && editor.SelectionLength > 0 && editor.SelectionOpacity == 1 &&
                editor.SelectionBrush == view.FindResource("TextSelection") &&
                editor.SelectionTextBrush == view.FindResource("Ink"), "selection must use a solid background behind dark text");
        }
        Check(view.MiniOriginal.SelectedText == view.Original.Text && view.MiniTranslation.Visibility == Visibility.Collapsed &&
            Equals(view.MiniCopyButton.ToolTip, "复制原文"), "mini source must show the original and use its own copy action");
        SwitchText(view.MiniOriginal, "查看译文");
        Check(view.MiniTranslation.Visibility == Visibility.Visible && view.MiniOriginal.Visibility == Visibility.Collapsed &&
            view.MiniOutput.Text == view.Output.Text && Equals(view.MiniCopyButton.ToolTip, "复制译文"),
            "the original must switch back without replacing the translation");
        Click(view.ExpandButton);
        view.Output.Text = "  中文 mixed";
        view.Output.Select(2, 8);
        view.Append(" 译文。  ");
        view.Finish(new TranslationPlan());
        Check(view.Output.SelectedText == "中文 mixed" && view.Output.Text == "中文 mixed 译文。",
            "floating translation lost its selection while streaming or trimming");
        view.Close();
    }

    static void CheckFloatingReading()
    {
        // WPF rounds each row to whole device pixels at the desktop scale.
        static bool Near(double value, double expected) => Math.Abs(value - expected) <= 1;
        var view = new Overlay();
        view.Chip.Visibility = Visibility.Collapsed;
        view.Card.Visibility = Visibility.Visible;
        var source = view.Original;
        var top = view.Body;
        const string original = "This traffic may have been sent by malicious software, a browser plug-in, or a script that sends automated requests. If you share your network connection, ask your administrator for help — a different computer using the same IP address may be responsible.";
        source.Text = string.Join(" ", Enumerable.Repeat(original, 3));
        view.Append("此流量可能是由恶意软件、浏览器插件或发送自动请求的脚本发送的。");
        Click(view.OriginalButton);
        Save(view,0,0,"floating-short.png");
        var bottom = (ScrollViewer)source.Template.FindName("PART_ContentHost", source);
        Check(Near(top.ViewportHeight, 54) && top.ScrollableHeight == 0 && Near(bottom.ViewportHeight, 42) &&
            bottom.ScrollableHeight > 0, $"two wrapped lines: {top.ViewportHeight}, {bottom.ViewportHeight}");
        source.Select(original.IndexOf("malicious",StringComparison.Ordinal),9);
        view.Append(string.Concat(Enumerable.Repeat("如果您共享网络连接，请向管理员寻求帮助。使用同一 IP 地址的另一台计算机也可能是原因。", 5)));
        view.Finish(new TranslationPlan());
        Save(view,0,0,"floating-long.png");
        Check(Near(top.ViewportHeight, 135) && Near(bottom.ViewportHeight, 105) &&
            top.ComputedVerticalScrollBarVisibility == Visibility.Visible &&
            bottom.ComputedVerticalScrollBarVisibility == Visibility.Visible,
            $"independent five-line previews: {top.ViewportHeight}, {bottom.ViewportHeight}");
        Check(source.IsReadOnly && source.SelectedText == "malicious" && ApplicationCommands.Copy.CanExecute(null,source) &&
            !ApplicationCommands.Cut.CanExecute(null,source), "streaming must preserve read-only source selection and copy");
        var height = view.Card.ActualHeight;
        var splitter = (ITransformProvider)new GridSplitterAutomationPeer(view.ReadingDivider);
        splitter.Move(0, 36);
        Save(view,0,0,"floating-translation-expanded.png");
        Check(Near(top.ViewportHeight, 171) && Near(bottom.ViewportHeight, 69) && Near(view.Card.ActualHeight, height),
            $"pulling down must reveal more translation: {top.ViewportHeight}, {bottom.ViewportHeight}");
        splitter.Move(0, -72);
        Save(view,0,0,"floating-source-expanded.png");
        Check(Near(top.ViewportHeight, 99) && Near(bottom.ViewportHeight, 141) && Near(view.Card.ActualHeight, height),
            "pulling up must reveal more source");
        source.ScrollToEnd();
        view.OverlayContent.UpdateLayout();
        double offset = source.VerticalOffset;
        Check(offset > 0 && top.VerticalOffset == 0, "scrolling the source moved the translation");
        top.ScrollToBottom();
        view.OverlayContent.UpdateLayout();
        Check(top.VerticalOffset > 0 && source.VerticalOffset == offset && source.SelectedText == "malicious",
            "scrolling the translation changed the source");
        Click(view.OriginalButton);
        Save(view,0,0,"floating-collapsed.png");
        Check(Near(top.ViewportHeight, 135) && top.VerticalOffset > 0 && view.ReadingDivider.Visibility == Visibility.Collapsed,
            "collapsing the original should keep the translation's reading position");
        Click(view.OriginalButton);
        for (int count = 1; count <= 5; count++)
        {
            view.Output.Text = string.Join("\n", Enumerable.Repeat("测试", count));
            source.Text = string.Join("\n", Enumerable.Repeat("Testing", count));
            Save(view,0,0,"floating-exact.png");
            Check((count == 1 ? top.ViewportHeight < 32 && bottom.ViewportHeight < 26 :
                Near(top.ViewportHeight, 27 * count) && Near(bottom.ViewportHeight, 21 * count)) &&
                top.ComputedVerticalScrollBarVisibility != Visibility.Visible &&
                bottom.ComputedVerticalScrollBarVisibility != Visibility.Visible,
                $"exact fit {count}: {top.ViewportHeight}/{top.ExtentHeight}, {bottom.ViewportHeight}/{bottom.ExtentHeight}");
        }
        view.Append("\n第六行");
        Save(view,0,0,"floating-six.png");
        Check(top.ScrollableHeight > 0 && bottom.ScrollableHeight == 0, "only translation needs scrolling");
        splitter.Move(0, 30);
        Save(view,0,0,"floating-six-expanded.png");
        Check(top.ScrollableHeight == 0 && bottom.ScrollableHeight > 0,
            "the scroll bar should follow whichever pane overflows after dragging");
        view.Close();
    }
}
