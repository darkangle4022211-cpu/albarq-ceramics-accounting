using System.Windows;
using System.Windows.Controls;

namespace ALBARQ.Desktop.Views;

public partial class DashboardView : UserControl
{
    public DashboardView() { InitializeComponent(); }

    /// <summary>Dashboard quick-action button handler — forwards to MainWindow.NavigateTo.</summary>
    private void QuickAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string view)
            MainWindow.NavigateTo(this, view);
    }
}
