using System;
using System.Windows;
using System.Windows.Input;

namespace QuickTranslate;

internal partial class UpdateWindow : Window
{
    internal event Action? InstallRequested;
    internal event Action? CheckRequested;
    internal event Action? CancelRequested;
    private UpdatePhase phase;

    internal UpdateWindow()
    {
        InitializeComponent();
        Dismiss.Click += (_, _) => Close();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Primary.Click += (_, _) =>
        {
            if (phase == UpdatePhase.Available) InstallRequested?.Invoke();
            else if (phase == UpdatePhase.Failed) CheckRequested?.Invoke();
            else Close();
        };
        Secondary.Click += (_, _) =>
        {
            if (phase is UpdatePhase.Downloading or UpdatePhase.Verifying or UpdatePhase.Waiting)
                CancelRequested?.Invoke();
            else Close();
        };
    }

    private void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (!Dismiss.IsMouseOver && e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    internal void Render(UpdatePhase state, BinRelease? next, double progress, string? error)
    {
        phase = state;
        string version = $"当前版本 {ReleaseUpdater.Current}";
        if (next != null) version += $"   ·   新版本 {next.Version}   ·   {next.Size / 1048576.0:0.#} MB";
        VersionText.Text = version;
        Meter.Visibility = state == UpdatePhase.Downloading ? Visibility.Visible : Visibility.Collapsed;
        Meter.Value = progress;
        var (title, text, action, alternative) = state switch
        {
            UpdatePhase.Available => ("发现新版本", "从 GitHub 下载并校验新版。BIN 会等你完成翻译和设置后再切换，保留原文、译文和偏好。", "立即更新", "稍后"),
            UpdatePhase.Downloading => ($"正在下载  {progress:P0}", "下载期间可以继续翻译，关闭此窗口不会中断更新。", "转到后台", "取消更新"),
            UpdatePhase.Verifying => ("正在校验新版", "正在检查文件和启动状态，完成后会在空闲时切换。", "转到后台", "取消更新"),
            UpdatePhase.Waiting => ("新版已就绪", "正在等待空闲。请完成当前翻译、编辑或设置，BIN 会自动切换。", "转到后台", "取消更新"),
            UpdatePhase.Installing => ("正在切换版本", "正在移交当前窗口和译文，请稍候。", "转到后台", ""),
            UpdatePhase.Failed => ("更新未完成", error ?? "请稍后重试。", "重新检查", "关闭"),
            UpdatePhase.Current => ("已是最新版本", "当前没有可用的新版。BIN 会在启动后自动检查更新。", "完成", ""),
            UpdatePhase.Installed => ("更新完成", "正在打开新版 BIN。", "完成", ""),
            _ => ("正在检查更新", "正在获取 GitHub 上的最新正式版本。", "转到后台", "")
        };
        Heading.Text = title;
        Description.Text = text;
        Primary.Content = action;
        Secondary.Content = alternative;
        Secondary.Visibility = alternative.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
}
