using System;
using System.Windows;
using ALBARQ.Core.Models;

namespace ALBARQ.Desktop.Views;

public partial class PaymentDialog : Window
{
    public decimal PaymentAmount { get; private set; }
    public int PaymentMethodId { get; private set; } = 1;
    public string Notes { get; private set; } = "";

    public PaymentDialog(Customer customer)
    {
        InitializeComponent();
        CustomerNameText.Text = customer.Name;
        BalanceText.Text = $"Outstanding balance: Rs.{customer.CurrentBalance:N2}";

        // Pre-fill the amount box with the full balance so a single Enter saves it
        AmountBox.Text = customer.CurrentBalance.ToString("N2");
        AmountBox.SelectAll();
        AmountBox.Focus();
    }

    /// <summary>Phase AW+ OCR-driven pre-fill. The dialog shows a free-form party
    /// name (from the OCR'd slip) and an amount — the user picks the matching
    /// customer from the dropdown or types a new name and saves. We DON'T pre-fill
    /// the balance (we don't have a customer object yet) so the field shows the
    /// OCR'd amount as a starting point.</summary>
    public PaymentDialog(string ocrPartyName, decimal ocrAmount, string? ocrReference = null, string title = "Record Payment (from OCR)")
    {
        InitializeComponent();
        Title = title;
        CustomerNameText.Text = $"Party from slip: {ocrPartyName ?? "(unknown)"}";
        BalanceText.Text = $"OCR amount: Rs.{(ocrAmount):N2}  — confirm the actual customer below.";
        AmountBox.Text = ocrAmount.ToString("N2");
        AmountBox.SelectAll();
        AmountBox.Focus();
        if (!string.IsNullOrWhiteSpace(ocrReference))
            NotesBox.Text = ocrReference;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!decimal.TryParse(AmountBox.Text, out var amt) || amt <= 0)
        {
            MessageBox.Show("Please enter a valid amount greater than zero.", "Invalid Amount",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        PaymentAmount = amt;

        if (MethodCombo.SelectedItem is System.Windows.Controls.ComboBoxItem mi
            && mi.Tag is string tag && int.TryParse(tag, out var mid))
        {
            PaymentMethodId = mid;
        }
        Notes = NotesBox.Text?.Trim() ?? "";

        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
