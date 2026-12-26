using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Controls.Primitives;

namespace ALBARQ.Desktop.Views;

public partial class NewSaleView : UserControl
{
    public NewSaleView() { InitializeComponent(); }

    /// <summary>
    /// Hotkeys (Phase B7+): F2 = focus the product picker, F9 = save, Esc = clear.
    /// Wired at the UserControl level so they fire from anywhere in the view.
    /// </summary>
    private void UserControl_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not ALBARQ.Desktop.ViewModels.NewSaleViewModel vm) return;

        // F2 — focus the product picker ComboBox
        if (e.Key == Key.F2)
        {
            FocusProductPicker();
            e.Handled = true;
            return;
        }
        // F9 or F4 — save invoice
        if (e.Key == Key.F9 || e.Key == Key.F4)
        {
            if (vm.SaveCommand.CanExecute(null))
            {
                vm.SaveCommand.Execute(null);
                e.Handled = true;
            }
            return;
        }
        // Esc — clear form (start a new invoice)
        if (e.Key == Key.Escape)
        {
            vm.NewInvoiceCommand.Execute(null);
            e.Handled = true;
            return;
        }
    }

    /// <summary>
    /// Find the product ComboBox in the visual tree and give it focus + open the
    /// dropdown. This is the user's "main entry point" per the simplified design.
    /// </summary>
    private void FocusProductPicker()
    {
        var cb = FindVisualChild<ComboBox>(this);
        if (cb == null) return;
        cb.Focus();
        // Open the dropdown so the user can immediately type a product name.
        System.Reflection.PropertyInfo? isDropDownOpen = typeof(ComboBox)
            .GetProperty("IsDropDownOpen", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        isDropDownOpen?.SetValue(cb, true);
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t) return t;
            var found = FindVisualChild<T>(child);
            if (found != null) return found;
        }
        return null;
    }
}
