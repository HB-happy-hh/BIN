using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace QuickTranslate;

// The app owns the operation. Reopening this view only renders the current snapshot.
public partial class UpdateRow : UserControl
{
    internal event Action? CheckRequested;
    internal event Action? InstallRequested;
    internal event Action? CancelRequested;
    private UpdatePhase phase;

    public UpdateRow()
    {
        InitializeComponent();
        ActionButton.Click += (_, _) =>
        {
            if (phase == UpdatePhase.Available) InstallRequested?.Invoke();
            else if (phase is UpdatePhase.Idle or UpdatePhase.Current or UpdatePhase.Failed)
                CheckRequested?.Invoke();
        };
        CancelButton.Click += (_, _) =>
        {
            if (phase is UpdatePhase.Downloading or UpdatePhase.Verifying or UpdatePhase.Waiting)
                CancelRequested?.Invoke();
        };
    }

    internal void Render(UpdatePhase state, Version? version, double progress, string? error)
    {
        phase = state;
        bool downloading = state == UpdatePhase.Downloading;
        bool transfer = state is UpdatePhase.Downloading or UpdatePhase.Verifying or UpdatePhase.Waiting or UpdatePhase.Installing;
        ActionButton.Visibility = transfer ? Visibility.Collapsed : Visibility.Visible;
        Transfer.Visibility = transfer ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.Visibility = state == UpdatePhase.Installing ? Visibility.Collapsed : Visibility.Visible;
        Meter.Visibility = downloading ? Visibility.Visible : Visibility.Collapsed;
        Meter.Value = Math.Clamp(progress, 0, 1);
        Status.MinWidth = downloading ? 39 : 0;
        Status.Text = state switch
        {
            UpdatePhase.Downloading => $"{Meter.Value * 100:0}%",
            UpdatePhase.Waiting => "等待空闲",
            UpdatePhase.Verifying or UpdatePhase.Installing => "正在更新…",
            _ => ""
        };
        Status.ToolTip = state == UpdatePhase.Waiting ? "完成当前翻译或保存设置后自动更新" : null;
        ActionButton.Content = state switch
        {
            UpdatePhase.Checking => "正在检查…",
            UpdatePhase.Current or UpdatePhase.Installed => "已是最新版",
            UpdatePhase.Available => $"更新至 {version}",
            UpdatePhase.Failed => "重新尝试",
            _ => "检查更新"
        };
        ActionButton.IsEnabled = state is not (UpdatePhase.Checking or UpdatePhase.Installed);
        ActionButton.ToolTip = state switch
        {
            UpdatePhase.Current => "再次检查更新",
            UpdatePhase.Failed => error,
            _ => null
        };
        AutomationProperties.SetHelpText(ActionButton, ActionButton.ToolTip as string ?? "");
    }
}
