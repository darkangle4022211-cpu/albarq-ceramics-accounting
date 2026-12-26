using System.Windows;
using System.Windows.Controls;
using ALBARQ.Core.Models;

namespace ALBARQ.Desktop.Views;
public partial class KhataListView : UserControl
{
    public KhataListView() { InitializeComponent(); }

    /// <summary>Double-click a customer row → open their CustomerDetailView ledger.</summary>
    private void CustomerRow_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (DataContext is not ALBARQ.Desktop.ViewModels.KhataListViewModel vm) return;
        if (vm.SelectedCustomer == null) return;

        var detailVm = ALBARQ.Desktop.App.Services?.GetService(typeof(ALBARQ.Desktop.ViewModels.CustomerDetailViewModel)) as ALBARQ.Desktop.ViewModels.CustomerDetailViewModel;
        if (detailVm == null) return;
        detailVm.LoadAsync(vm.SelectedCustomer.Id);
        var detailView = new CustomerDetailView { DataContext = detailVm };
        var win = System.Windows.Window.GetWindow(this);
        if (win is ALBARQ.Desktop.MainWindow mw)
        {
            // Use the navigate helper but with a pre-loaded VM
            mw.MainContent.Content = detailView;
            mw.CurrentView = "customerdetail";
        }
    }
}
