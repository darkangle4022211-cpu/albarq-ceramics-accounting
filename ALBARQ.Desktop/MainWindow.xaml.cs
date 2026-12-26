using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using ALBARQ.Core.Enums;
using ALBARQ.Core.Interfaces;
using ALBARQ.Desktop.Views;
using ALBARQ.Services;
using Microsoft.Extensions.DependencyInjection;

namespace ALBARQ.Desktop;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    private readonly IServiceProvider _services;
    private readonly IWaterTanksService _businessUnits;

    private string _currentView = "dashboard";

    /// <summary>
    /// Phase B2: nav items visible ONLY for the Water Tanks business. Ceramics
    /// (tiles &amp; sanitary) doesn't deliver water tanks, so the "A↔B Transfer"
    /// (water tank A-grade vs B-grade) and "Trucks" (Mazda delivery) views are
    /// hidden when the user is running the ceramics shell.
    ///
    /// Anything not in this set is shown for both businesses.
    /// </summary>
    private static readonly HashSet<string> WaterTanksOnlyNav = new(StringComparer.OrdinalIgnoreCase)
    {
        "trucks",          // Truck utilization / Mazda delivery log
    };

    /// <summary>FR-UX-002: tracks the currently-displayed view so the sidebar can
    /// highlight the matching button via a DataTrigger. Set by Navigate() each
    /// time the user clicks a nav button (or via the public NavigateTo() helper).
    /// INPC: the sidebar's DataTrigger watches this via MultiBinding; without
    /// change notification the indicator would only re-evaluate once at load.</summary>
    public string CurrentView
    {
        get => _currentView;
        set
        {
            if (_currentView == value) return;
            _currentView = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public MainWindow(IServiceProvider services, IWaterTanksService businessUnits)
    {
        InitializeComponent();
        _services = services;
        _businessUnits = businessUnits;
        Loaded += MainWindow_Loaded;
        Activated += (s, e) => { if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; };
        PreviewKeyDown += MainWindow_PreviewKeyDown;
    }

    private void MainWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        switch (e.Key)
        {
            case System.Windows.Input.Key.F1:
                LaunchQuickReceiveStockWindow();
                e.Handled = true;
                break;
            case System.Windows.Input.Key.F2:
                Navigate("newsale");
                e.Handled = true;
                break;
            case System.Windows.Input.Key.F3:
                Navigate("saleslist");
                e.Handled = true;
                break;
            case System.Windows.Input.Key.F5:
                Navigate("documents");
                e.Handled = true;
                break;
            case System.Windows.Input.Key.F6:
                Navigate("stock");
                e.Handled = true;
                break;
            case System.Windows.Input.Key.F7:
                Navigate("khata");
                e.Handled = true;
                break;
            case System.Windows.Input.Key.F8:
                Navigate("reports");
                e.Handled = true;
                break;
            case System.Windows.Input.Key.F9:
                Navigate("settings");
                e.Handled = true;
                break;
            case System.Windows.Input.Key.F10:
                Navigate("backuprestore");
                e.Handled = true;
                break;
            case System.Windows.Input.Key.F11:
                Navigate("balancesheet");
                e.Handled = true;
                break;
            case System.Windows.Input.Key.F12:
                Navigate("ai");
                e.Handled = true;
                break;
        }
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            // Load saved language preference (instant EN ⇄ Roman Urdu toggle)
            LocalizationManager.Initialize();
            // Phase B2: hide nav items that don't apply to the active business.
            ApplyNavVisibility();
            Navigate("dashboard");
        }
        catch (Exception ex)
        {
            try
            {
                System.IO.File.WriteAllText(
                    System.IO.Path.Combine(App.AppDataPath, $"main-load-crash-{DateTime.Now:yyyyMMddHHmmss}.log"),
                    $"MainWindow_Loaded failed\n\n{ex.GetType().FullName}: {ex.Message}\n\n{ex.StackTrace}");
            }
            catch { }
            System.Windows.MessageBox.Show(
                $"Main window load failed:\n\n{ex.GetType().Name}: {ex.Message}",
                "AL-BARQ Error",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// Phase B2: hide sidebar buttons that don't apply to the active business.
    /// Anything tagged with a value in <see cref="WaterTanksOnlyNav"/> is shown
    /// only when CurrentBusinessUnit == WaterTanks; everything else is always
    /// shown. Called on Loaded and after SwitchBusiness_Click.
    /// </summary>
    public void ApplyNavVisibility()
    {
        if (NavStack == null) return;  // XAML not loaded yet (defensive)
        var active = _businessUnits.CurrentBusinessUnit;
        foreach (var child in NavStack.Children)
        {
            if (child is Button btn && btn.Tag is string tag)
            {
                bool waterTanksOnly = WaterTanksOnlyNav.Contains(tag);
                bool show = !waterTanksOnly || active == BusinessUnit.WaterTanks;
                btn.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    private void WriteCrashLog(string source, Exception ex)
    {
        try
        {
            var path = System.IO.Path.Combine(App.AppDataPath, $"crash-{DateTime.Now:yyyyMMddHHmmss}.log");
            System.IO.File.WriteAllText(path,
                $"Source: {source}\nTime: {DateTime.Now}\n\n{ex.GetType().FullName}: {ex.Message}\n\n{ex.StackTrace}");
        }
        catch { }
    }

    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
            Navigate(tag);
    }

    /// <summary>Public entry point so child views (Dashboard quick-action buttons, etc.)
    /// can request navigation without the XAML Click handler wiring. Walks the visual
    /// tree to find this window and calls its Navigate method.</summary>
    public static void NavigateTo(DependencyObject source, string view)
    {
        var win = System.Windows.Window.GetWindow(source);
        if (win is MainWindow mw) mw.Navigate(view);
    }

    // Navigation journal: back-stack of view tags, plus a forward-stack for after a GoBack.
    // Limited to 50 entries to prevent unbounded growth.
    private readonly Stack<string> _backStack = new();
    private readonly Stack<string> _forwardStack = new();
    private const int MaxJournalSize = 50;

    /// <summary>
    /// <summary>
    /// Phase B6+: callback target for OcrScanViewModel.OpenInNewPurchase /
    /// OpenInNewSale / OpenInDetectedForm. Navigates to the requested view and,
    /// when the view's VM exposes <c>LoadFromOcrResult(OcrResult)</c>, pre-fills it
    /// from the OCR extraction. Falls back to "just navigate" if the target VM
    /// doesn't support pre-fill yet.
    ///
    /// Phase AW+ extension: the Khata route opens a modal PaymentDialog (since
    /// the destination is a single record, not a full view). The dialog is
    /// shown with the OCR'd party name + amount as pre-fill; the user picks
    /// the actual customer and confirms the amount.
    /// </summary>
    private void RouteFromOcrScan(string viewTag, OcrResult result)
    {
        if (viewTag == "khata")
        {
            // Modal flow: show a payment dialog with OCR pre-fill. The user
            // picks which customer (or supplier) the slip is about, confirms
            // the amount, and the dialog saves the payment to that party's
            // khata. Falls through to navigating to the khata list afterwards.
            ShowOcrKhataDialog(result);
            Navigate("khata");
            return;
        }
        if (viewTag == "quickstock")
        {
            // Lightweight stock intake — the QuickStockView is a normal UserControl
            // so we just navigate + pre-fill.
            Navigate(viewTag);
            if (MainContent.Content is FrameworkElement fe && fe.DataContext != null)
            {
                var loadMethod = fe.DataContext.GetType().GetMethod("LoadFromOcrResult",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                try { loadMethod?.Invoke(fe.DataContext, new object[] { result }); }
                catch { /* VM didn't accept it — non-fatal */ }
            }
            return;
        }
        // Phase BI Plus v20 (OcrRouteFix): the "purchase" route opens the new
        // QuickReceiveStock modal (v20 path) with the OCR data pre-filled.
        // Previously OCR routed Purchase bills to the OLD NewPurchaseView,
        // which doesn't have the v20 auto-fill / auto-create-category fixes —
        // so saves would silently fail and never appear in the register.
        if (viewTag == "purchase")
        {
            LaunchQuickReceiveStockWindow(result);
            return;
        }
        Navigate(viewTag);
        // After Navigate(), MainContent.Content holds the destination view.
        // Hand the OCR data to the VM so the user sees pre-filled fields instead
        // of an empty form they have to retype.
        if (MainContent.Content is FrameworkElement fe2 && fe2.DataContext != null)
        {
            var loadMethod = fe2.DataContext.GetType().GetMethod("LoadFromOcrResult",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            try { loadMethod?.Invoke(fe2.DataContext, new object[] { result }); }
            catch { /* VM didn't accept it — non-fatal */ }
        }
    }

    /// <summary>Phase AW+ OCR-driven khata flow. Shows a modal dialog with the
    /// OCR'd party name + amount as pre-fill. The user picks which customer (or
    /// supplier) the slip is about, confirms the amount, and the dialog saves
    /// the payment to that party's khata. The dialog returns the chosen party
    /// type and amount so the caller can refresh the destination view.</summary>
    private void ShowOcrKhataDialog(OcrResult result)
    {
        var amount = result.KhataAmount ?? 0m;
        var party = result.KhataPartyName ?? "";
        var reference = result.KhataReference;
        // We don't yet know if the OCR'd party is a customer or supplier. Show
        // a small chooser first.
        var chooser = new Views.OcrKhataPartyChooser(party, amount, reference);
        chooser.Owner = this;
        var dr = chooser.ShowDialog();
        if (dr != true || chooser.SelectedCustomer == null) return;
        var dialog = new Views.PaymentDialog(chooser.SelectedCustomer);
        dialog.Owner = this;
        // Override the default full-balance pre-fill if we have an OCR amount.
        if (amount > 0)
        {
            // PaymentDialog pre-fills with the customer's balance; override with OCR amount.
            // Use reflection-free: just set the text after the dialog loads.
            dialog.Loaded += (_, _) =>
            {
                // Find the AmountBox and pre-fill
                if (dialog.FindName("AmountBox") is System.Windows.Controls.TextBox tb)
                {
                    tb.Text = amount.ToString("N2");
                    tb.SelectAll();
                    tb.Focus();
                }
            };
        }
        dialog.ShowDialog();
    }

    /// Navigate to a view tag, pushing the previous view onto the back-stack. Pass
    /// recordHistory=false for in-page navigation (e.g. selecting a different customer
    /// in the supplier list — that shouldn't pollute the back button).
    /// </summary>
    private void Navigate(string view, bool recordHistory = true)
    {
        try
        {
            // Phase BI Plus v12: special case — "purchase" opens the QuickReceiveStockView
            // as a modal Window (it's not a navigable UserControl like the others).
            // Mirrors StockListView.ReceiveStock_Click but launchable directly from the sidebar.
            if (view == "purchase")
            {
                LaunchQuickReceiveStockWindow();
                return;
            }

            // Push the current view onto the back-stack BEFORE switching, but only if
            // the user is moving to a different view (and we weren't explicitly told
            // not to record).
            if (recordHistory && !string.IsNullOrEmpty(CurrentView) && CurrentView != view)
            {
                _backStack.Push(CurrentView);
                if (_backStack.Count > MaxJournalSize) TrimOldest(_backStack);
                // Any new navigation invalidates the forward stack
                _forwardStack.Clear();
            }

            // FR-UX-002: highlight the matching nav button via the DataTrigger
            CurrentView = view;
            MainContent.Content = view switch
            {
                "dashboard" => new DashboardView { DataContext = _services.GetRequiredService<ViewModels.DashboardViewModel>() },
                "newsale" => new NewSaleView { DataContext = _services.GetRequiredService<ViewModels.NewSaleViewModel>() },
                "saleslist" => new SalesListView { DataContext = _services.GetRequiredService<ViewModels.SalesListViewModel>() },
                "documents" => new Views.DocumentCenterView { DataContext = _services.GetRequiredService<ViewModels.DocumentCenterViewModel>() },
                "newpurchase" => new NewPurchaseView { DataContext = _services.GetRequiredService<ViewModels.NewPurchaseViewModel>() },
                "purchaselist" => new Views.PurchaseListView { DataContext = _services.GetRequiredService<ViewModels.PurchaseListViewModel>() },
                "khata" => new KhataListView { DataContext = _services.GetRequiredService<ViewModels.KhataListViewModel>() },
                "customerdetail" => new CustomerDetailView { DataContext = _services.GetRequiredService<ViewModels.CustomerDetailViewModel>() },
                "stock" => new StockListView { DataContext = _services.GetRequiredService<ViewModels.StockListViewModel>() },
                // Phase AW+ OCR redesign: lightweight stock intake (informal deliveries,
                // no supplier bill). Different from the full NewPurchaseView.
                "quickstock" => new Views.QuickStockView { DataContext = _services.GetRequiredService<ViewModels.QuickStockViewModel>() },
                "trucks" => new TrucksView { DataContext = _services.GetRequiredService<ViewModels.TrucksViewModel>() },
                "trash" => new TrashView { DataContext = _services.GetRequiredService<ViewModels.TrashViewModel>() },
                "reports" => new ReportsView { DataContext = _services.GetRequiredService<ViewModels.ReportsViewModel>() },
                "balancesheet" => new Views.BalanceSheetView { DataContext = _services.GetRequiredService<ViewModels.BalanceSheetViewModel>() },
                "ocrscan" => new Views.OcrScanView
                {
                    // OcrScanViewModel isn't in DI because its constructor needs the
                    // route callback (an instance method on this MainWindow). We
                    // resolve IOcrService through DI and supply the callback inline.
                    DataContext = new ViewModels.OcrScanViewModel(
                        _services.GetRequiredService<ALBARQ.Services.IOcrService>(),
                        (viewTag, result) => RouteFromOcrScan(viewTag, result))
                },
                "ai" => new AiAssistView { DataContext = _services.GetRequiredService<ViewModels.AiAssistViewModel>() },
                "settings" => new SettingsView { DataContext = _services.GetRequiredService<ViewModels.SettingsViewModel>() },
                "excelimport" => new Views.ExcelImportView { DataContext = _services.GetRequiredService<ViewModels.ExcelImportViewModel>() },
                "backuprestore" => new Views.BackupRestoreView { DataContext = _services.GetRequiredService<ViewModels.BackupRestoreViewModel>() },
                _ => new DashboardView { DataContext = _services.GetRequiredService<ViewModels.DashboardViewModel>() }
            };
        }
        catch (Exception ex)
        {
            try
            {
                System.IO.File.WriteAllText(
                    System.IO.Path.Combine(App.AppDataPath, $"navigate-crash-{DateTime.Now:yyyyMMddHHmmss}.log"),
                    $"Navigate({view}) failed\n\n{ex.GetType().FullName}: {ex.Message}\n\n{ex.StackTrace}");
            }
            catch { }
            MessageBox.Show($"Failed to load view '{view}': {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// Phase BI Plus v12: launches the QuickReceiveStockView (single-screen
    /// receive-stock + auto-create-item form) as a modal Window. Wired to the
    /// "Receive Stock (Purchase)" sidebar nav button so the shop owner has
    /// one-click access to the most common shop action.
    /// </summary>
    private void LaunchQuickReceiveStockWindow(OcrResult? ocrResult = null)
    {
        try
        {
            var vm = _services.GetService(typeof(ViewModels.QuickReceiveStockViewModel))
                      as ViewModels.QuickReceiveStockViewModel;
            if (vm == null)
            {
                MessageBox.Show("Could not resolve QuickReceiveStockViewModel from DI.",
                    "Receive Stock", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            // Phase BI Plus v20: when the user saves a purchase inside the
            // QuickReceiveStock modal, refresh the Purchase Register AND the
            // Stock List so the new row + new stock show up immediately on
            // return. Previously only PurchaseListView was refreshed, which
            // meant users on the Stock List would see stale data after saving
            // and had to navigate away + back to see the new stock.
            EventHandler<ALBARQ.Core.Models.Purchase> onSaved = (_, __) =>
            {
                // Refresh whatever view is currently visible (Purchase Register, Stock List, or New Sale).
                if (MainContent.Content is FrameworkElement fe)
                {
                    if (fe.DataContext is ViewModels.PurchaseListViewModel plvm)
                        _ = plvm.RefreshAsync();
                    if (fe.DataContext is ViewModels.StockListViewModel slvm)
                        slvm.RefreshCommand.Execute(null);
                    if (fe.DataContext is ViewModels.NewSaleViewModel nsvm)
                        _ = nsvm.LoadItemsAsync();
                }
                // Also refresh the StockListViewModel AND PurchaseListViewModel
                // via DI so the next time the user navigates to either page,
                // fresh data is shown even if they were on a different view
                // when saving. (Previously only StockListViewModel was
                // refreshed via DI — PurchaseListViewModel stayed stale until
                // the user navigated to it, then re-created, then called
                // RefreshAsync from its own constructor.)
                var stockVm = _services.GetService(typeof(ViewModels.StockListViewModel))
                              as ViewModels.StockListViewModel;
                if (stockVm?.RefreshCommand.CanExecute(null) == true)
                    stockVm.RefreshCommand.Execute(null);
                var purchaseListVm = _services.GetService(typeof(ViewModels.PurchaseListViewModel))
                                 as ViewModels.PurchaseListViewModel;
                if (purchaseListVm != null)
                    _ = purchaseListVm.RefreshAsync();
            };
            vm.PurchaseSaved += onSaved;
            _ = vm.LoadAsync();
            // Phase BI Plus v20 (OcrRouteFix): if we were launched from the OCR
            // scanner, pre-fill the form from the extracted bill data so the
            // user only has to review and click Save Purchase.
            if (ocrResult != null)
            {
                vm.LoadFromOcrResult(ocrResult);
            }
            var view = new Views.QuickReceiveStockView { DataContext = vm };
            var win = new Window
            {
                Title = "Receive Stock (Quick) — AL-BARQ",
                Content = view,
                Owner = this,
                Width = 1100,
                Height = 720,
                MinWidth = 900,
                MinHeight = 600,
                Background = System.Windows.Media.Brushes.White
            };
            win.ShowDialog();
            vm.PurchaseSaved -= onSaved;
            // Phase BI Plus v20: belt-and-suspenders. Even if the PurchaseSaved
            // event didn't fire (e.g. user cancelled the save), make sure the
            // Stock List is fresh so navigating there shows the latest data.
            // The PurchaseListViewModel gets a fresh instance each navigation
            // (see Navigate() above) so we don't need to refresh it here.
            var stockVmAfter = _services.GetService(typeof(ViewModels.StockListViewModel))
                              as ViewModels.StockListViewModel;
            if (stockVmAfter?.RefreshCommand.CanExecute(null) == true)
                stockVmAfter.RefreshCommand.Execute(null);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not open Receive Stock window: {ex.Message}",
                "Receive Stock", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static void TrimOldest(Stack<string> stack)
    {
        // Stack has no RemoveAt; rebuild without the oldest (bottom) entry.
        var items = stack.ToList();
        items.RemoveAt(0);
        stack.Clear();
        foreach (var item in items) stack.Push(item);
    }

    /// <summary>Pop the back-stack and navigate to it. Pushes the current view onto
    /// the forward-stack so a GoForward can re-enter it. No-op if the back-stack is
    /// empty (e.g. user is on the dashboard, the initial view).</summary>
    public void GoBack()
    {
        if (_backStack.Count == 0) { StatusText.Text = "● No back history"; return; }
        var target = _backStack.Pop();
        _forwardStack.Push(CurrentView);
        if (_forwardStack.Count > MaxJournalSize) TrimOldest(_forwardStack);
        Navigate(target, recordHistory: false);  // do NOT re-push onto back
    }

    public void GoForward()
    {
        if (_forwardStack.Count == 0) { StatusText.Text = "● No forward history"; return; }
        var target = _forwardStack.Pop();
        _backStack.Push(CurrentView);
        if (_backStack.Count > MaxJournalSize) TrimOldest(_backStack);
        Navigate(target, recordHistory: false);
    }

    public bool CanGoBack => _backStack.Count > 0;
    public bool CanGoForward => _forwardStack.Count > 0;

    private void BackButton_Click(object sender, RoutedEventArgs e) => GoBack();
    private void ForwardButton_Click(object sender, RoutedEventArgs e) => GoForward();

    private void BrowseBack_Executed(object sender, System.Windows.Input.ExecutedRoutedEventArgs e) => GoBack();
    private void BrowseForward_Executed(object sender, System.Windows.Input.ExecutedRoutedEventArgs e) => GoForward();
    private void BrowseBack_CanExecute(object sender, System.Windows.Input.CanExecuteRoutedEventArgs e) => e.CanExecute = CanGoBack;
    private void BrowseForward_CanExecute(object sender, System.Windows.Input.CanExecuteRoutedEventArgs e) => e.CanExecute = CanGoForward;

    /// <summary>Phase B1: reopens the business launcher so the user can manage
    /// the other business. The launcher sets the new business via WaterTanksService
    /// and saves to settings; we then re-render the current view so any data
    /// bound to the active business refreshes.</summary>
    private void SwitchBusiness_Click(object sender, RoutedEventArgs e)
    {
        var selector = new BusinessSelectorWindow();
        // Use the same pattern as App.OnStartup: show launcher, get selection, refresh.
        selector.ShowDialog();
        // After the user picks (or cancels), the WaterTanksService is already updated
        // by the selector itself. Trigger a data refresh by re-navigating to dashboard.
        if (selector.Selected.HasValue)
        {
            _businessUnits.SetActive(selector.Selected.Value);
            // Phase B2: swap the sidebar theme + show/hide the right nav items for the
            // newly-active business. Both calls are idempotent and safe to re-run.
            ALBARQ.Desktop.Themes.ThemeManager.Apply(selector.Selected.Value);
            ApplyNavVisibility();
            OnPropertyChanged(nameof(ActiveBusinessName));
            Navigate("dashboard");
        }
    }

    /// <summary>Read-only binding for the sidebar "Active Business" label.</summary>
    public string ActiveBusinessName => _businessUnits.ActiveBusinessName;

    private void BusinessUnitCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Phase B1: the sidebar toggle is now a "Switch Business" link that
        // reopens the BusinessSelectorWindow. The dropdown code is kept for
        // back-compat with the XAML resource but is no longer reachable.
    }

    private void LanguageToggle_Click(object sender, RoutedEventArgs e)
    {
        // FR-BRN-004: instant EN ⇄ Roman Urdu toggle via .resx localization
        var current = LocalizationManager.CurrentLanguage;
        var newLang = current == LocalizationManager.English
            ? LocalizationManager.RomanUrdu
            : LocalizationManager.English;

        // Persist
        var settings = _services.GetRequiredService<ISettingsRepository>();
        settings.Set("language", newLang);

        // Apply — this swaps the merged dictionary at runtime
        LocalizationManager.SetLanguage(newLang);

        // Visual feedback in the status text
        var langName = newLang == LocalizationManager.English ? "English" : "Roman Urdu (اردو)";
        if (StatusText != null) StatusText.Text = $"● Language: {langName}";
    }

    /// <summary>
    /// NFR-MNT-002: update the footer "last backup time" line. Called from
    /// BackupRestoreViewModel after a successful backup.
    /// </summary>
    public static void UpdateBackupText(string path, DateTime when)
    {
        if (Application.Current?.MainWindow is not MainWindow mw) return;
        if (mw.BackupText != null)
        {
            mw.BackupText.Text = $"● Last backup: {when:dd-MMM HH:mm} → {System.IO.Path.GetFileName(path)}";
        }
    }

    /// <summary>
    /// Update the footer "● AI Disabled / Enabled" indicator. Called from
    /// OnStartup (initial state) and SettingsViewModel.SaveAsync.
    /// </summary>
    public static void UpdateAiStatus(bool enabled, bool hasKey)
    {
        if (Application.Current?.MainWindow is not MainWindow mw) return;
        if (mw.StatusText == null) return;
        if (!enabled)
            mw.StatusText.Text = "● AI Disabled";
        else if (!hasKey)
            mw.StatusText.Text = "● AI Enabled (no API key — local only)";
        else
            mw.StatusText.Text = "● AI Enabled (Groq)";
    }
}
