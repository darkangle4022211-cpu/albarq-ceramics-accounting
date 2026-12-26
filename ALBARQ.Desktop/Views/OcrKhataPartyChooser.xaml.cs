using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using ALBARQ.Data.Repositories;
using Microsoft.Extensions.DependencyInjection;

namespace ALBARQ.Desktop.Views;

/// <summary>
/// Phase AW+ OCR-driven khata party chooser. The OCR extracted a party name
/// from a payment slip ("محمد احمد paid Rs 5000"). The user picks which
/// customer (or supplier) the slip is about. We pre-populate the ComboBox
/// with the OCR'd name so a single Enter creates the customer if missing.
/// </summary>
public partial class OcrKhataPartyChooser : Window
{
    public Customer? SelectedCustomer { get; private set; }
    public bool SwitchedToSupplier { get; private set; }

    public OcrKhataPartyChooser(string ocrPartyName, decimal ocrAmount, string? ocrReference)
    {
        InitializeComponent();
        OcrPartyText.Text = string.IsNullOrWhiteSpace(ocrPartyName) ? "(name not detected)" : ocrPartyName;
        OcrAmountText.Text = $"Rs. {ocrAmount:N2}" + (string.IsNullOrWhiteSpace(ocrReference) ? "" : $"  ·  Note: {ocrReference}");
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Populate the customer dropdown with all customers in the active business.
        var customerRepo = App.Services.GetService<ICustomerRepository>();
        if (customerRepo == null) return;
        var customers = customerRepo.GetAll().ToList();
        CustomerCombo.ItemsSource = customers;
        // Pre-select the OCR'd name (or the first customer, or empty).
        if (!string.IsNullOrWhiteSpace(OcrPartyText.Text) && OcrPartyText.Text != "(name not detected)")
        {
            // Place the OCR'd name in the editable textbox. If it matches an
            // existing customer, the dropdown auto-selects that customer.
            CustomerCombo.Text = OcrPartyText.Text;
            var match = customers.FirstOrDefault(c =>
                string.Equals(c.Name, OcrPartyText.Text, StringComparison.OrdinalIgnoreCase) ||
                c.Name.Contains(OcrPartyText.Text, StringComparison.OrdinalIgnoreCase));
            if (match != null)
            {
                CustomerCombo.SelectedItem = match;
                ShowBalance(match);
            }
        }
        CustomerCombo.Focus();
    }

    private void ShowBalance(Customer c)
    {
        BalanceText.Text = $"Outstanding balance: Rs.{c.CurrentBalance:N2}    (will be deducted by the payment amount)";
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        // If the typed name matches an existing customer, use that.
        if (CustomerCombo.SelectedItem is Customer existing)
        {
            SelectedCustomer = existing;
            DialogResult = true;
            Close();
            return;
        }
        // Otherwise, create a new customer with the typed name.
        var name = CustomerCombo.Text?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            MessageBox.Show("Please pick or type a customer name.", "Missing name",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var customerRepo = App.Services.GetService<ICustomerRepository>();
        if (customerRepo == null) { DialogResult = false; Close(); return; }
        // Create a new customer. Phase AW+: opening balance = 0, current balance
        // = 0; the payment recorded from the OCR will become the first transaction.
        var newCust = new Customer
        {
            Name = name,
            Phone = "",
            Address = "",
            OpeningBalance = 0m,
            CurrentBalance = 0m,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        try
        {
            newCust.Id = customerRepo.Insert(newCust);
            SelectedCustomer = newCust;
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not create customer: {ex.Message}", "Create failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void SwitchToSupplier_Click(object sender, RoutedEventArgs e)
    {
        // Phase AW+ future: route to a SupplierPaymentDialog. For now, just
        // inform the user that supplier payments aren't OCR-supported yet.
        MessageBox.Show(
            "Supplier payment OCR flow is coming soon. For now, use the khata " +
            "screen to record a supplier payment manually, or pick a customer " +
            "above if the slip is actually a customer receipt.",
            "Supplier OCR — coming soon",
            MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
