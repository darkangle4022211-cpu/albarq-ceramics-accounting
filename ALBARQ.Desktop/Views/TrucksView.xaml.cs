using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ALBARQ.Desktop.Views;

public partial class TrucksView : UserControl
{
    public TrucksView() { InitializeComponent(); }

    /// <summary>Pressing Enter in any form field saves the truck.</summary>
    private void TextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (DataContext is not ViewModels.TrucksViewModel vm) return;
        if (vm.SaveCommand.CanExecute(null)) vm.SaveCommand.Execute(null);
        if (sender is TextBox tb)
            tb.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
    }
}
