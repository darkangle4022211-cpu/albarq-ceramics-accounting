using System.Windows;
using System.Windows.Controls;

namespace ALBARQ.Desktop.Views;

public partial class NewPurchaseView : UserControl
{
    public NewPurchaseView() { InitializeComponent(); }

    /// <summary>Jump to the Stock page so the user can add a product before buying.</summary>
    private void GoToStock_Click(object sender, RoutedEventArgs e)
    {
        MainWindow.NavigateTo(this, "stock");
    }

    /// <summary>Phase B14: jump to the Purchases Register (the new "View All Purchases" page).</summary>
    private void GoToPurchaseList_Click(object sender, RoutedEventArgs e)
    {
        MainWindow.NavigateTo(this, "purchaselist");
    }
}
