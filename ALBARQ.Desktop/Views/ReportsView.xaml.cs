using System;
using System.ComponentModel;
using System.Windows.Controls;
using ALBARQ.Desktop.ViewModels;

namespace ALBARQ.Desktop.Views;

public partial class ReportsView : UserControl
{
    public ReportsView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void ReportsView_Loaded(object sender, System.Windows.RoutedEventArgs e)
    {
        // Trigger initial refresh when the view loads
        if (DataContext is ReportsViewModel vm && vm.Snapshot == null)
        {
            _ = vm.RefreshAsync();
        }
    }

    private void OnDataContextChanged(object sender, System.Windows.DependencyPropertyChangedEventArgs e)
    {
        // Trigger refresh whenever the VM changes (e.g. user navigates back to this tab)
        if (e.NewValue is ReportsViewModel vm && vm.Snapshot == null)
        {
            _ = vm.RefreshAsync();
        }
    }

    /// <summary>
    /// Show/hide the custom date range row based on whether the user picked "Custom Range".
    /// </summary>
    private void PeriodCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox cb) return;
        CustomRangeGrid.Visibility = (cb.SelectedItem as string) == "Custom Range"
            ? System.Windows.Visibility.Visible
            : System.Windows.Visibility.Collapsed;
    }
}