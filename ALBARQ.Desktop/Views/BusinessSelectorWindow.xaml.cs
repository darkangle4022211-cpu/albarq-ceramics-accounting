using System.Windows;
using ALBARQ.Core.Enums;
using ALBARQ.Core.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace ALBARQ.Desktop.Views;

/// <summary>
/// Launcher shown at app start (and whenever the user clicks "Switch Business"
/// in the main window header). Lets the user pick which business to manage.
///
/// Phase B1: the app now supports TWO distinct businesses. No "Combined" view.
/// The choice is persisted in settings; the app reopens to the last-used business
/// unless the user explicitly switches.
/// </summary>
public partial class BusinessSelectorWindow : Window
{
    public BusinessUnit? Selected { get; private set; }

    public BusinessSelectorWindow()
    {
        InitializeComponent();
    }

    private void CeramicsTile_Click(object sender, RoutedEventArgs e)
    {
        Selected = BusinessUnit.Ceramics;
        PersistAndClose(BusinessUnit.Ceramics);
    }

    private void WaterTanksTile_Click(object sender, RoutedEventArgs e)
    {
        Selected = BusinessUnit.WaterTanks;
        PersistAndClose(BusinessUnit.WaterTanks);
    }

    private void PersistAndClose(BusinessUnit unit)
    {
        try
        {
            var settings = App.Services?.GetService<ISettingsRepository>();
            if (settings != null)
            {
                settings.Set("active_business_unit", ((int)unit).ToString());
                var bu = App.Services?.GetService<ALBARQ.Core.Interfaces.IWaterTanksService>();
                bu?.SetActive(unit);
            }
        }
        catch { /* persistence is best-effort */ }
        DialogResult = true;
        Close();
    }
}
