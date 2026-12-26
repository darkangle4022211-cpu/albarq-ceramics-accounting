using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ALBARQ.Desktop.ViewModels;

namespace ALBARQ.Desktop.Views;

public partial class CustomerDetailView : UserControl
{
    public CustomerDetailView() { InitializeComponent(); }

    /// <summary>Phase BI Plus v20 (Add Money to Khata): when the user clicks the
    /// prominent "💰 Add Money to Khata" button at the top, scroll down to
    /// the Record Payment card and focus the amount field so the user can
    /// just type the amount and press Receive.</summary>
    private void AddMoneyQuickButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (RecordPaymentCard == null) return;
            // Scroll the Record Payment card into view
            RecordPaymentCard.BringIntoView();
            // Find the amount TextBox inside the card and focus it
            var amountBox = FindVisualChild<TextBox>(RecordPaymentCard);
            if (amountBox != null)
            {
                amountBox.Focus();
                amountBox.SelectAll();
                // Briefly pulse the card border so the user knows where focus is
                PulseBorder(RecordPaymentCard);
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[CustomerDetailView] AddMoneyQuickButton_Click failed");
        }
    }

    /// <summary>Phase BI Plus v20 (Add Items to Debt): when the user clicks the
    /// prominent "📦 Add Items to Debt" button at the top, scroll down to
    /// the "Add Item to Khata" card and focus the Item Name field. The user
    /// can then type the item, qty, rate, and click + Add Item. The amount
    /// is added to the customer's running balance.</summary>
    private void AddItemsQuickButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (AddItemToKhataCard == null) return;
            AddItemToKhataCard.BringIntoView();
            // Find the first TextBox (Item Name) inside the card and focus it
            var itemNameBox = FindVisualChild<TextBox>(AddItemToKhataCard);
            if (itemNameBox != null)
            {
                itemNameBox.Focus();
                itemNameBox.SelectAll();
                PulseBorder(AddItemToKhataCard);
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[CustomerDetailView] AddItemsQuickButton_Click failed");
        }
    }

    /// <summary>Phase BI Plus v20 (save-purchase-bug-hunt): direct Click handler
    /// for the + Add Item button. The Command binding was silently failing
    /// because the [RelayCommand] source generator did NOT generate the
    /// AddManualItemCommand property. Calling VM.AddManualItemAsync() directly
    /// guarantees the save runs and the customer's balance updates.</summary>
    private async void AddManualItemButton_Click(object sender, RoutedEventArgs e)
    {
        Serilog.Log.Information("[CustomerDetailView] AddManualItemButton_Click FIRED");
        if (DataContext is not CustomerDetailViewModel vm)
        {
            Serilog.Log.Error("[CustomerDetailView] AddManualItemButton_Click: DataContext is not CustomerDetailViewModel");
            MessageBox.Show("Add Item: DataContext is wrong. Please close and reopen this page.",
                "Add Item — Wiring Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        try
        {
            await vm.AddManualItemAsync();
            // After saving, the form is cleared by the VM. Re-focus the
            // Item Name field so the user can immediately type the next item.
            if (AddItemToKhataCard != null)
            {
                var itemNameBox = FindVisualChild<TextBox>(AddItemToKhataCard);
                itemNameBox?.Focus();
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[CustomerDetailView] AddManualItemButton_Click: AddManualItemAsync threw");
            MessageBox.Show(
                $"Add Item failed:\n\n{ex.GetType().Name}: {ex.Message}",
                "Add Item — Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>Direct Click handler for the "Receive" payment button. The
    /// RelayCommand source generator did NOT generate the RecordPaymentCommand
    /// property — calling vm.RecordPaymentAsync() directly guarantees the
    /// payment is saved and the balance updates.</summary>
    private async void ReceivePaymentButton_Click(object sender, RoutedEventArgs e)
    {
        Serilog.Log.Information("[CustomerDetailView] ReceivePaymentButton_Click FIRED");
        if (DataContext is not CustomerDetailViewModel vm) return;
        try { await vm.RecordPaymentAsync(); }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[CustomerDetailView] ReceivePaymentButton_Click: RecordPaymentAsync threw");
            MessageBox.Show($"Receive Payment failed: {ex.Message}", "Receive Payment", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>Direct Click handler for the Write-off Bad Debt button.</summary>
    private async void WriteOffButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not CustomerDetailViewModel vm) return;
        try { await vm.WriteOffAsync(); }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[CustomerDetailView] WriteOffButton_Click: WriteOffAsync threw");
            MessageBox.Show($"Write-off failed: {ex.Message}", "Write Off", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T t) return t;
            var deeper = FindVisualChild<T>(child);
            if (deeper != null) return deeper;
        }
        return null;
    }

    private static void PulseBorder(Border border)
    {
        var origBrush = border.BorderBrush;
        var origThick = border.BorderThickness;
        border.BorderBrush = Brushes.Gold;
        border.BorderThickness = new Thickness(4);
        var d = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        d.Tick += (_, _) =>
        {
            border.BorderBrush = origBrush;
            border.BorderThickness = origThick;
            d.Stop();
        };
        d.Start();
    }
}
