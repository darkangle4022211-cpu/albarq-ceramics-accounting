using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ALBARQ.Desktop.ViewModels;

namespace ALBARQ.Desktop.Views;

public partial class ExpensesView : UserControl
{
    public ExpensesView() { InitializeComponent(); }

    /// <summary>
    /// Force all form bindings to commit their current values to the VM
    /// BEFORE the Save command runs. Belt-and-suspenders: even if a binding
    /// hasn't fired UpdateSource (e.g., user clicks Save without leaving the
    /// last textbox), the values are committed here.
    /// </summary>
    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        CommitBindings();
    }

    private void CommitBindings()
    {
        // Walk the visual tree, find every TextBox + DatePicker, and force its
        // binding expression to push the current value to the source.
        UpdateBindings(this);
    }

    private static void UpdateBindings(DependencyObject root)
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is TextBox tb && tb.GetBindingExpression(TextBox.TextProperty) is BindingExpression beTb)
                beTb.UpdateSource();
            else if (child is DatePicker dp && dp.GetBindingExpression(DatePicker.SelectedDateProperty) is BindingExpression beDp)
                beDp.UpdateSource();
            UpdateBindings(child);
        }
    }
}
