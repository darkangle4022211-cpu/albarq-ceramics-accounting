using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ALBARQ.Desktop.ViewModels;

namespace ALBARQ.Desktop.Views;

public partial class PurchaseListView : UserControl
{
    public PurchaseListView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => HookVm();
    }

    private PurchaseListViewModel? _hookedVm;

    private void HookVm()
    {
        if (_hookedVm != null)
            _hookedVm.EditPurchaseRequested -= LaunchEditDialog;
        _hookedVm = DataContext as PurchaseListViewModel;
        if (_hookedVm != null)
            _hookedVm.EditPurchaseRequested += LaunchEditDialog;
    }

    /// <summary>
    /// Phase BI Plus v2: VM raises EditPurchaseRequested(purchaseId) when the
    /// user clicks "✏️ Edit Selected". We launch a fresh QuickReceiveStockView
    /// in edit mode (OpenForEditAsync) as a modal Window, then refresh the
    /// purchase list + stock list when the dialog closes.
    /// </summary>
    private void LaunchEditDialog(int purchaseId)
    {
        var vm = App.Services?.GetService(typeof(ViewModels.QuickReceiveStockViewModel))
                 as ViewModels.QuickReceiveStockViewModel;
        if (vm == null)
        {
            MessageBox.Show("Could not resolve QuickReceiveStockViewModel from DI.",
                "Edit Purchase", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        _ = vm.LoadAsync();
        _ = vm.OpenForEditAsync(purchaseId);
        var view = new Views.QuickReceiveStockView { DataContext = vm };
        var win = new Window
        {
            Title = $"Edit Purchase #{purchaseId} — AL-BARQ",
            Content = view,
            Owner = Window.GetWindow(this),
            Width = 1100,
            Height = 720,
            MinWidth = 900,
            MinHeight = 600,
            Background = System.Windows.Media.Brushes.White
        };
        win.ShowDialog();
        // Refresh this list + the stock list so any change shows up immediately.
        if (DataContext is PurchaseListViewModel listVm && listVm.RefreshCommand.CanExecute(null))
            listVm.RefreshCommand.Execute(null);
        // The stock list is a separate view; refresh it via DI so the next
        // time the user navigates there, the new stock qty + weighted cost are visible.
        var stockVm = App.Services?.GetService(typeof(ViewModels.StockListViewModel))
                      as ViewModels.StockListViewModel;
        if (stockVm?.RefreshCommand.CanExecute(null) == true)
            stockVm.RefreshCommand.Execute(null);
    }

    /// <summary>
    /// Phase M: double-click any row to open its PDF receipt — same as the
    /// "📄 Open Selected File" button. The user was annoyed at having to
    /// click-select then click-open, so we made it one double-click.
    /// </summary>
    private void Grid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Ignore double-clicks on the header row / scrollbar
        if (e.OriginalSource is not DataGridRow &&
            e.OriginalSource is not TextBlock) return;
        if (DataContext is not PurchaseListViewModel vm) return;
        if (vm.OpenSelectedFileCommand.CanExecute(null))
            vm.OpenSelectedFileCommand.Execute(null);
    }
}