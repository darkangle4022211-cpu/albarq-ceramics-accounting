using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ALBARQ.Desktop.ViewModels;

namespace ALBARQ.Desktop.Views;

public partial class SalesListView : UserControl
{
    public SalesListView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => HookVm();
    }

    private SalesListViewModel? _hookedVm;

    private void HookVm()
    {
        if (_hookedVm != null)
            _hookedVm.EditSaleRequested -= LaunchEditDialog;
        _hookedVm = DataContext as SalesListViewModel;
        if (_hookedVm != null)
            _hookedVm.EditSaleRequested += LaunchEditDialog;
    }

    /// <summary>
    /// Phase BI Plus v5: VM raises EditSaleRequested(saleId) when the user
    /// clicks "Edit Selected". We launch a fresh NewSaleView window in edit
    /// mode (LoadSaleForEditAsync) as a modal Window, then refresh the sales
    /// list + stock list when the dialog closes.
    /// </summary>
    private void LaunchEditDialog(int saleId)
    {
        var vm = App.Services?.GetService(typeof(ViewModels.NewSaleViewModel))
                 as ViewModels.NewSaleViewModel;
        if (vm == null)
        {
            MessageBox.Show("Could not resolve NewSaleViewModel from DI.",
                "Edit Sale", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        _ = vm.LoadSaleForEditAsync(saleId);
        var view = new Views.NewSaleView { DataContext = vm };
        var win = new Window
        {
            Title = $"Edit Sale #{saleId} — AL-BARQ",
            Content = view,
            Owner = Window.GetWindow(this),
            Width = 1200,
            Height = 800,
            MinWidth = 1000,
            MinHeight = 700,
            Background = System.Windows.Media.Brushes.White
        };
        win.ShowDialog();
        // Refresh this list + the stock list so any change shows up immediately
        if (DataContext is SalesListViewModel listVm && listVm.RefreshCommand.CanExecute(null))
            listVm.RefreshCommand.Execute(null);
        var stockVm = App.Services?.GetService(typeof(ViewModels.StockListViewModel))
                      as ViewModels.StockListViewModel;
        if (stockVm?.RefreshCommand.CanExecute(null) == true)
            stockVm.RefreshCommand.Execute(null);
    }

    /// <summary>
    /// Phase O: double-click any row to open its PDF invoice in the system
    /// default viewer. Mirrors the Purchases Register's UX (added in Phase M).
    /// </summary>
    private void Grid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DataGridRow &&
            e.OriginalSource is not TextBlock) return;
        if (DataContext is not SalesListViewModel vm) return;
        if (vm.OpenInvoiceCommand.CanExecute(null))
            vm.OpenInvoiceCommand.Execute(null);
    }
}