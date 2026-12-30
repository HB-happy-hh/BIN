using QuickTranslate;
using System;
using System.Windows;

internal static partial class Program
{
    static void CheckUpdateWindow()
    {
        var next = new BinRelease(new Version(0, 8, 0), new Uri("https://example.invalid/"), 174023671, new string('a', 64));
        var view = new UpdateWindow();
        int installs = 0, checks = 0, cancels = 0;
        view.InstallRequested += () => installs++;
        view.CheckRequested += () => checks++;
        view.CancelRequested += () => cancels++;
        try
        {
            view.Render(UpdatePhase.Checking, null, 0, null);
            Check(view.Secondary.Visibility == Visibility.Collapsed && view.Meter.Visibility == Visibility.Collapsed,
                "no update action while checking");
            view.Render(UpdatePhase.Available, next, 0, null);
            Save(view, 446, 0, "update-available.png");
            Check(view.VersionText.Text.Contains(next.Version.ToString()) &&
                view.VersionText.Text.Contains(ReleaseUpdater.Current.ToString()) &&
                Equals(view.Primary.Content, "立即更新") && Equals(view.Secondary.Content, "稍后") &&
                view.Primary.ActualWidth > 75 && installs == 0, "show versions and require a click");
            Click(view.Primary);
            Check(installs == 1, "install action");
            view.Render(UpdatePhase.Downloading, next, .42, null);
            Save(view, 446, 0, "update-progress.png");
            Check(view.Meter.Value == .42 && view.Meter.Visibility == Visibility.Visible &&
                Equals(view.Primary.Content, "转到后台"), "download status");
            Click(view.Secondary);
            view.Render(UpdatePhase.Waiting, next, 1, null);
            Click(view.Secondary);
            Check(cancels == 2 && installs == 1, "download and pending install can both be cancelled");
            view.Render(UpdatePhase.Installing, next, 1, null);
            Check(view.Secondary.Visibility == Visibility.Collapsed, "no repeated install during handoff");
            view.Render(UpdatePhase.Failed, null, 0, "连接失败");
            Click(view.Primary);
            Check(checks == 1 && installs == 1 && view.Description.Text == "连接失败", "retry checks before downloading");
            view.Render(UpdatePhase.Current, null, 0, null);
            Check(!view.VersionText.Text.Contains("新版本") && view.Meter.Visibility == Visibility.Collapsed,
                "never offer an update when current");
        }
        finally { view.Close(); }
        var later = new UpdateWindow();
        later.InstallRequested += () => installs++;
        later.Render(UpdatePhase.Available, next, 0, null);
        Click(later.Secondary);
        Check(installs == 1, "later must not install anything");
    }
}
