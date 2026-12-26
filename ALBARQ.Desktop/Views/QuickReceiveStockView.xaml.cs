using System;
using System.Windows;
using System.Windows.Controls;
using ALBARQ.Desktop.ViewModels;

namespace ALBARQ.Desktop.Views;

public partial class QuickReceiveStockView : UserControl
{
    public QuickReceiveStockView()
    {
        InitializeComponent();
        PreviewKeyDown += QuickReceiveStockView_PreviewKeyDown;
    }

    private void QuickReceiveStockView_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.F4)
        {
            SavePurchaseButton_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    /// <summary>Phase BI Plus v20 (save-purchase-bug-hunt): direct Click handler
    /// for the New button. Replaces the Command binding which was silently
    /// failing in the WPF runtime — the click never reached the VM. The
    /// binding-based version is still on the button as a fallback, but the
    /// direct handler is guaranteed to fire.</summary>
    private void NewButton_Click(object sender, RoutedEventArgs e)
    {
        Serilog.Log.Information("[QuickReceiveStockView] NewButton_Click fired");
        if (DataContext is QuickReceiveStockViewModel vm)
        {
            vm.NewPurchase();
        }
        else
        {
            Serilog.Log.Warning("[QuickReceiveStockView] NewButton_Click: DataContext is not QuickReceiveStockViewModel. DataContext={DataContext}",
                DataContext?.GetType().FullName ?? "null");
        }
    }

    /// <summary>Phase BI Plus v20 (save-purchase-bug-hunt): direct Click handler
    /// for the Save Purchase button. We call vm.SaveAsync() directly instead
    /// of going through the [RelayCommand]-generated SaveAsyncCommand —
    /// because the source generator did NOT generate that property, the
    /// original Command="{Binding SaveAsyncCommand}" was binding to a
    /// non-existent property and silently failing. This handler is the
    /// actual path the click takes now.</summary>
    private async void SavePurchaseButton_Click(object sender, RoutedEventArgs e)
    {
        Serilog.Log.Information("[QuickReceiveStockView] SavePurchaseButton_Click FIRED. DataContext={DataContext}",
            DataContext?.GetType().FullName ?? "null");
        if (DataContext is not QuickReceiveStockViewModel vm)
        {
            Serilog.Log.Error("[QuickReceiveStockView] SavePurchaseButton_Click: DataContext is null or wrong type. DataContext={DataContext}",
                DataContext?.GetType().FullName ?? "null");
            MessageBox.Show($"Save Purchase: DataContext is not QuickReceiveStockViewModel.\n\nDataContext: {DataContext?.GetType().FullName ?? "null"}",
                "Save Purchase — Wiring Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        try
        {
            await vm.SaveAsync();
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[QuickReceiveStockView] SavePurchaseButton_Click: SaveAsync threw");
            MessageBox.Show(
                $"Save Purchase failed:\n\n{ex.GetType().Name}: {ex.Message}\n\nStack trace:\n{ex.StackTrace}",
                "Save Purchase — Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}