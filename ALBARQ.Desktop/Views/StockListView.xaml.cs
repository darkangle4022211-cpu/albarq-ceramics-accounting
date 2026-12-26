using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ALBARQ.Desktop.ViewModels;

namespace ALBARQ.Desktop.Views;

public partial class StockListView : UserControl
{
    public StockListView() { InitializeComponent(); }

    /// <summary>Pressing Enter in any TextBox in the form saves the item.</summary>
    private void TextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (DataContext is not ViewModels.StockListViewModel vm) return;
        if (vm.SaveCommand.CanExecute(null)) vm.SaveCommand.Execute(null);
        // Move focus to the next field (or off the form) so the user keeps typing if needed
        if (sender is TextBox tb)
        {
            tb.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        }
    }

    /// <summary>
    /// Phase C: open the receive-stock form as a modal. Resolves a fresh
    /// NewPurchaseViewModel from DI (AddTransient — new instance per click
    /// matches the existing per-navigation behavior of the old New Purchase
    /// page). After the dialog closes, refresh the stock list so any new
    /// StockQtyA/StockQtyB values from saved purchases show up immediately.
    /// </summary>
    private void ReceiveStock_Click(object sender, RoutedEventArgs e)
    {
        // Phase BI: launch the new QuickReceiveStockView as a host window —
        // single-screen flow that replaces the 2-step "New Item → Receive Stock"
        // path. The old ReceiveStockDialog still works for users who prefer it.
        var vm = App.Services?.GetService(typeof(ViewModels.QuickReceiveStockViewModel)) as ViewModels.QuickReceiveStockViewModel;
        if (vm == null)
        {
            MessageBox.Show("Could not resolve the QuickReceiveStockViewModel from the DI container.",
                "Receive Stock", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        _ = vm.LoadAsync();
        var view = new Views.QuickReceiveStockView { DataContext = vm };
        var win = new Window
        {
            Title = "Receive Stock (Quick) — AL-BARQ",
            Content = view,
            Owner = Window.GetWindow(this),
            Width = 1100,
            Height = 720,
            MinWidth = 900,
            MinHeight = 600,
            Background = System.Windows.Media.Brushes.White
        };
        win.ShowDialog();
        // After the user finishes receiving stock, refresh the grid so the new
        // StockQtyA/StockQtyB (computed by PurchaseRepository on save) is visible.
        if (DataContext is ViewModels.StockListViewModel stockVm
            && stockVm.RefreshCommand.CanExecute(null))
        {
            stockVm.RefreshCommand.Execute(null);
        }
    }
}
