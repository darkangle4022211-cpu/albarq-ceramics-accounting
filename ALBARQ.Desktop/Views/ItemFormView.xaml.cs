using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ALBARQ.Desktop.ViewModels;

namespace ALBARQ.Desktop.Views;

public partial class ItemFormView : UserControl
{
    public ItemFormView()
    {
        InitializeComponent();
        PreviewKeyDown += ItemFormView_PreviewKeyDown;
    }

    private void ItemFormView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5)
        {
            SaveItemButton_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    /// <summary>Pressing Enter in any TextBox in the form saves the item.</summary>
    private async void TextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (DataContext is not ItemFormViewModel vm) return;
        try { await vm.SaveAsync(); } catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[ItemFormView] Enter-key SaveAsync threw");
            MessageBox.Show($"Save failed: {ex.Message}", "Save Item", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        if (sender is TextBox tb)
        {
            tb.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        }
    }

    /// <summary>Phase BI Plus v20 (save-purchase-bug-hunt): direct Click handler
    /// for the Save Item button. The Command binding was silently failing
    /// because the [RelayCommand] source generator did NOT generate the
    /// SaveCommand property. Calling vm.SaveAsync() directly guarantees the
    /// save actually runs. The new item is added to the items table and
    /// appears in the Stock List the next time it's loaded.</summary>
    private async void SaveItemButton_Click(object sender, RoutedEventArgs e)
    {
        Serilog.Log.Information("[ItemFormView] SaveItemButton_Click FIRED. DataContext={DataContext}",
            DataContext?.GetType().FullName ?? "null");
        if (DataContext is not ItemFormViewModel vm)
        {
            Serilog.Log.Error("[ItemFormView] SaveItemButton_Click: DataContext is not ItemFormViewModel");
            MessageBox.Show("Save Item: DataContext is wrong. Please close and reopen this window.",
                "Save Item — Wiring Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        try
        {
            var saved = await vm.SaveAsync();
            if (saved != null)
            {
                Serilog.Log.Information("[ItemFormView] SaveItem OK: id={Id} name='{Name}' stockA={A} stockB={B}",
                    saved.Id, saved.Name, saved.StockQtyA, saved.StockQtyB);
                MessageBox.Show(
                    $"Saved '{saved.Name}' (SKU {saved.SKU}).\n\nStockQtyA: {saved.StockQtyA:N2}\nStockQtyB: {saved.StockQtyB:N2}\n\n" +
                    "The item is now in the Stock List. Click 'Stock List' in the sidebar to see it.",
                    "Save Item — Success", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                Serilog.Log.Warning("[ItemFormView] SaveAsync returned null");
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[ItemFormView] SaveItemButton_Click: SaveAsync threw");
            MessageBox.Show(
                $"Save Item failed:\n\n{ex.GetType().Name}: {ex.Message}\n\nStack trace:\n{ex.StackTrace}",
                "Save Item — Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>Phase BI Plus v20: direct Click handler for the Delete button.</summary>
    private async void DeleteItemButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ItemFormViewModel vm) return;
        try { await vm.DeleteSelectedAsync(); }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[ItemFormView] DeleteItemButton_Click: DeleteSelectedAsync threw");
            MessageBox.Show($"Delete failed: {ex.Message}", "Delete Item", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>Phase BI Plus v20: focus the A-Grade Stock field. Called by
    /// QuickReceiveStockViewModel when the user clicks Save Purchase with
    /// stock=0 — the user has to type a quantity, so we send focus there
    /// (and pulse the field red) instead of just flashing a MessageBox they
    /// might dismiss without reading.</summary>
    public void FocusAGradeStockBox()
    {
        if (StockABox != null)
        {
            StockABox.Focus();
            StockABox.SelectAll();
            PulseRed(StockABox);
        }
    }

    /// <summary>Briefly flash the TextBox border red to draw the eye.</summary>
    private static void PulseRed(TextBox tb)
    {
        var orig = tb.BorderBrush;
        var origThick = tb.BorderThickness;
        tb.BorderBrush = Brushes.Red;
        tb.BorderThickness = new Thickness(2);
        var d = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        d.Tick += (_, _) =>
        {
            tb.BorderBrush = orig;
            tb.BorderThickness = origThick;
            d.Stop();
        };
        d.Start();
    }
}
