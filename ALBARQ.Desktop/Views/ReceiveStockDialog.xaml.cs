using System.Windows;
using ALBARQ.Desktop.ViewModels;

namespace ALBARQ.Desktop.Views;

/// <summary>
/// Phase C: modal wrapper around NewPurchaseView. Triggered from the Stock
/// section's "📥 Receive Stock" button (per the Q1 decision — fold the
/// purchase workflow into the Stock section). The dialog hosts the existing
/// NewPurchaseView UserControl, so all the line-item / true-cost / expense
/// logic is reused unchanged.
///
/// Lifecycle:
///   - NewPurchaseViewModel is AddTransient in DI, so each Receive Stock click
///     gets a fresh VM (and fresh form state). Matches the existing nav-based
///     behaviour for NewPurchaseView.
///   - When the user clicks "Save" inside the form, the VM writes a PDF to
///     %LOCALAPPDATA%\ALBARQ\purchases\ and then calls Reset() — the form
///     stays open for another entry (matches the multi-bill-per-day workflow).
///   - User closes the window manually when done. No result needed; the Stock
///     list refreshes via its existing command after the dialog closes (the
///     StockListViewModel will pick up the new StockQty* on next refresh).
/// </summary>
public partial class ReceiveStockDialog : Window
{
    public ReceiveStockDialog(NewPurchaseViewModel vm)
    {
        InitializeComponent();
        Host.Content = new NewPurchaseView { DataContext = vm };
    }
}
