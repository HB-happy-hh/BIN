using QuickTranslate;
using System;
using System.IO;
using System.Windows;
using System.Windows.Media;

internal static partial class Program
{
    static void CheckUpdateRow()
    {
        var key = new ApiKeyStore(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid()+".test-key"));
        key.Save("sample-key-01");
        var api = new SampleApi();
        var saved = new TranslationPreferences(ModelNames.Pro, ThinkingLevel.Max, true);
        using var service = new TranslationEngines(key, new DeepSeekClient(api), saved.Model);
        var panel = new DeepSeekSettings(service, null, saved);
        var row = panel.Updates;
        var next = new Version(0, 8, 0);
        var root = (FrameworkElement)panel.Content;
        int installs = 0, checks = 0, cancels = 0;
        row.InstallRequested += () => installs++;
        row.CheckRequested += () => checks++;
        row.CancelRequested += () => cancels++;
        double Top(FrameworkElement control) => control.TranslatePoint(new Point(), root).Y;
        void Capture(string name, bool narrow = false) =>
            RenderPreview(root, (int)(narrow ? panel.MinWidth : panel.Width), (int)(narrow ? panel.MinHeight : panel.Height),
                $"update-row-{name}.png", Brushes.White, scale: 2);
        try
        {
            Click(row.ActionButton);
            Check(checks == 1 && installs == 0, "checking must not install");
            row.Render(UpdatePhase.Checking, null, 0, null);
            Check(!row.ActionButton.IsEnabled && row.Transfer.Visibility == Visibility.Collapsed, "disable duplicate checks");
            row.Render(UpdatePhase.Available, next, 0, null);
            Capture("available");
            var y = Top(row);
            var saveY = Top(panel.SaveSettings);
            Check(y >= Top(panel.ContextOption)+panel.ContextOption.ActualHeight && y+row.ActualHeight<=saveY &&
                Equals(row.ActionButton.Content, "更新至 0.8.0") && row.ActionButton.IsEnabled &&
                !row.ActionButton.IsDefault && panel.CanReload(saved,false) && installs == 0, "inline consent and layout");
            Click(row.ActionButton);
            Check(installs == 1 && !panel.Confirmed, "install must not submit settings");
            row.Render(UpdatePhase.Downloading, next, .42, null);
            Capture("progress");
            var fill = (FrameworkElement)row.Meter.Template.FindName("PART_Indicator", row.Meter);
            Check(row.Status.Text=="42%" && row.Meter.ActualWidth>90 && row.Meter.Visibility==Visibility.Visible &&
                Math.Abs(fill.ActualWidth - row.Meter.ActualWidth*.42)<1 && row.CancelButton.Visibility==Visibility.Visible &&
                row.ActionButton.Visibility==Visibility.Collapsed && Top(row)==y && Top(panel.SaveSettings)==saveY,
                "download state must keep progress, cancellation and save controls in place");
            Check(panel.CanReload(saved,false) && panel.Draft==saved && api.Visits==0, "updates must not modify translation settings");
            row.Render(UpdatePhase.Downloading,next,1,null);
            Capture("narrow",true);
            Check(row.Status.Text=="100%" && row.Meter.ActualWidth>60 && row.CancelButton.ActualWidth>42 &&
                Top(panel.SaveSettings)+panel.SaveSettings.ActualHeight<=panel.MinHeight &&
                Top(row)+row.ActualHeight<=Top(panel.SaveSettings), "small settings must still show progress and controls");
            Click(row.CancelButton);
            row.Render(UpdatePhase.Verifying,next,1,null);
            Click(row.CancelButton);
            row.Render(UpdatePhase.Waiting,next,1,null);
            Capture("waiting");
            Click(row.CancelButton);
            Check(cancels==3 && row.Status.Text=="等待空闲" && row.Meter.Visibility==Visibility.Collapsed,
                "allow cancellation before replacement");
            row.Render(UpdatePhase.Installing,next,1,null);
            Click(row.CancelButton);
            Check(cancels==3 && row.CancelButton.Visibility==Visibility.Collapsed && row.Status.Text=="正在更新…",
                "no cancellation after the switch starts");
            row.Render(UpdatePhase.Failed,next,0,"连接失败");
            Click(row.ActionButton);
            Check(checks==2 && installs==1 && Equals(row.ActionButton.Content,"重新尝试") &&
                Equals(row.ActionButton.ToolTip,"连接失败") && panel.Feedback.Text=="", "retry checks without polluting key validation");
            row.Render(UpdatePhase.Current,null,0,null);
            Capture("current");
            Check(Equals(row.ActionButton.Content,"已是最新版") && row.Transfer.Visibility==Visibility.Collapsed &&
                row.ActionButton.IsEnabled && panel.CanReload(saved,false), "current version and manual recheck");
            panel.ContextOption.IsChecked = false;
            row.Render(UpdatePhase.Waiting, next, 1, null);
            Check(!panel.CanReload(saved,false) && panel.ContextOption.IsChecked == false,
                "unsaved settings must defer installation and survive progress changes");
        }
        finally { panel.Close(); key.Clear(); }
    }
}
