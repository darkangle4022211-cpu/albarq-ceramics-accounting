using System.Windows;
using System.Windows.Controls;
using ALBARQ.Desktop.ViewModels;

namespace ALBARQ.Desktop.Views;

public partial class BalanceSheetView : UserControl
{
    public BalanceSheetView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            // Auto-refresh on first load
            if (DataContext is BalanceSheetViewModel vm && vm.Snapshot == null)
                vm.RefreshCommand.Execute(null);
        };
    }

    /// <summary>
    /// Show the custom-range DatePickers only when "Custom Range" is picked.
    /// Other presets auto-refresh via the VM's OnSelectedPresetChanged.
    /// </summary>
    private void PeriodCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PeriodCombo == null || DataContext is not BalanceSheetViewModel vm) return;
        var idx = PeriodCombo.SelectedIndex;
        var preset = idx >= 0 && idx < vm.PresetOptions.Length ? vm.PresetOptions[idx] : "ThisFiscalYear";
        vm.SelectedPreset = preset;
        CustomRangeGrid.Visibility = preset == "Custom" ? Visibility.Visible : Visibility.Collapsed;
        // Note: vm.OnSelectedPresetChanged only triggers Refresh when preset != "Custom";
        // for Custom the user clicks "Go".
    }
}