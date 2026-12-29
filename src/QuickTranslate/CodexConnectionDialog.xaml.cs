using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Effects;

namespace QuickTranslate;

// This dialog only grants permission. Checking the account and fetching models
// happen outside it, after the second, explicit confirmation.
internal partial class CodexConnectionDialog : Window
{
    internal static bool IsOpen { get; private set; }

    internal static bool Confirm(Window owner)
    {
        if (IsOpen) return false;
        IsOpen = true;
        try
        {
            var dialog = new CodexConnectionDialog { Owner = owner, Topmost = owner.Topmost };
            return dialog.ShowDialog() == true;
        }
        finally { IsOpen = false; }
    }

    internal CodexConnectionDialog()
    {
        InitializeComponent();
        Loaded += (_, _) => Connect.Focus();
        Exit.Click += (_, _) => Close();
        Connect.Click += (_, _) => ShowNotice(true);
        Back.Click += (_, _) => ShowNotice(false);
        Approve.Click += (_, _) =>
        {
            if (Notice.Visibility == Visibility.Visible) DialogResult = true;
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (Notice.Visibility == Visibility.Visible) ShowNotice(false);
            else Close();
        };
    }

    private void ShowNotice(bool show)
    {
        Front.IsEnabled = !show;
        Front.Effect = show ? new BlurEffect { Radius = 5 } : null;
        Notice.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        // Keep the focus on Cancel until the user deliberately chooses Confirm.
        if (show) Back.Focus();
        else Connect.Focus();
    }

    private void DragTitle(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && !Exit.IsMouseOver) DragMove();
    }
}
