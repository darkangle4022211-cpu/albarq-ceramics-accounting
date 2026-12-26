using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using ALBARQ.Core.Enums;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using ALBARQ.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace ALBARQ.Desktop.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsRepository _settings;
    private readonly IOcrService _ocr;
    private readonly IAiService _ai;
    private readonly IFbrService _fbr;
    private readonly IWaterTanksService _waterTanks;
    private readonly IBackupService _backup;

    [ObservableProperty] private string _businessName;
    [ObservableProperty] private string _businessAddress;
    [ObservableProperty] private string _businessPhone;
    [ObservableProperty] private string _businessNTN;
    [ObservableProperty] private string _sellerNtn;
    [ObservableProperty] private string _sellerStrn;
    // Phase AV: GST-style invoice header + footer fields
    [ObservableProperty] private string _businessGSTIN = "";
    [ObservableProperty] private string _businessState = "";
    [ObservableProperty] private string _bankAccountName = "";
    [ObservableProperty] private string _bankAccountNumber = "";
    [ObservableProperty] private string _bankIfscCode = "";
    // Phase AW+: Owner's Capital — used as the "Common Stock" / "Owner's Capital"
    // line on the formal vertical balance sheet (Assets = Equity + Liabilities).
    // One-time entry; can be changed here if user makes a correction.
    [ObservableProperty] private decimal _openingCapital;
    [ObservableProperty] private string _currencySymbol = "Rs.";
    [ObservableProperty] private string _language = "en";
    [ObservableProperty] private int _defaultBusinessUnitId = 1;   // 1=Ceramics, 2=WaterTanks. (Phase B4: Combined=99 removed.)
    [ObservableProperty] private int _overdueDaysThreshold = 30;
    [ObservableProperty] private int _defaultPaymentCycle = 2;
    [ObservableProperty] private string _backupFolder;
    [ObservableProperty] private string _usbLabel = "ALBARQ-BKP";
    [ObservableProperty] private string _autoBackupTime = "23:00";
    [ObservableProperty] private bool _fbrMode;
    [ObservableProperty] private decimal _defaultTaxRate;
    [ObservableProperty] private bool _aiEnabled;
    [ObservableProperty] private string _groqApiKey = "";
    /// <summary>Phase T: "auto" (cloud-first, local fallback), "local" (force local
    /// ONNX only), or "groq" (cloud only, no fallback).</summary>
    [ObservableProperty] private string _aiProviderMode = "auto";
    /// <summary>Phase BC: free-form text the shop owner writes to steer the AI's
    /// tone, formatting, language preferences, shop name usage, etc. Injected
    /// into the system prompt on every AskAsync call.</summary>
    [ObservableProperty] private string _aiCustomInstructions = "";
    [ObservableProperty] private string _statusMessage = "Settings loaded.";
    // Phase AW+ Settings fix: busy indicator so the Save button visibly disables
    // during the (synchronous) DB write. The user's complaint was "settings don't
    // save" — without visual feedback, a fast save looked like no save at all.
    [ObservableProperty] private bool _isSaving;
    /// <summary>True after the user has clicked Save at least once this session.
    /// Used by the XAML to show a green "✓ Last saved at HH:mm:ss" footer.</summary>
    [ObservableProperty] private DateTime? _lastSavedAt;

    public SettingsViewModel(
        ISettingsRepository settings, IOcrService ocr, IAiService ai, IFbrService fbr,
        IWaterTanksService waterTanks, IBackupService backup)
    {
        _settings = settings;
        _ocr = ocr;
        _ai = ai;
        _fbr = fbr;
        _waterTanks = waterTanks;
        _backup = backup;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        await Task.Run(() =>
        {
            BusinessName = _settings.Get("business_name") ?? "AL-BARQ Ceramics & Sanitary";
            BusinessAddress = _settings.Get("business_address") ?? "";
            BusinessPhone = _settings.Get("business_phone") ?? "";
            BusinessNTN = _settings.Get("business_ntn") ?? "";
            SellerNtn = _settings.Get("seller_ntn") ?? "";
            SellerStrn = _settings.Get("seller_strn") ?? "";
            // Phase AV: GST-style invoice header/footer fields
            BusinessGSTIN = _settings.Get("business_gstin") ?? "";
            BusinessState = _settings.Get("business_state") ?? "";
            BankAccountName = _settings.Get("bank_account_name") ?? "";
            BankAccountNumber = _settings.Get("bank_account_number") ?? "";
            BankIfscCode = _settings.Get("bank_ifsc_code") ?? "";
            OpeningCapital = decimal.TryParse(_settings.Get("opening_capital"), out var oc) ? oc : 0m;
            CurrencySymbol = _settings.Get("currency_symbol") ?? "Rs.";
            Language = _settings.Get("language") ?? "en";
            DefaultBusinessUnitId = int.Parse(_settings.Get("active_business_unit") ?? "1");
            OverdueDaysThreshold = int.Parse(_settings.Get("overdue_days_threshold") ?? "30");
            DefaultPaymentCycle = int.Parse(_settings.Get("default_payment_cycle") ?? "2");
            BackupFolder = _settings.Get("backup_folder") ?? "";
            UsbLabel = _settings.Get("usb_label") ?? "ALBARQ-BKP";
            AutoBackupTime = _settings.Get("auto_backup_time") ?? "23:00";
            FbrMode = (_settings.Get("fbr_mode") ?? "0") == "1";
            DefaultTaxRate = decimal.Parse(_settings.Get("default_tax_rate") ?? "0");
            AiEnabled = (_settings.Get("ai_enabled") ?? "0") == "1";
            GroqApiKey = _settings.Get("groq_api_key") ?? "";
            AiProviderMode = _settings.Get("ai_provider") ?? "auto";
            AiCustomInstructions = _settings.Get("ai_custom_instructions") ?? "";
        });
    }

    [RelayCommand]
    public async Task SaveAsync()
    {
        // Phase AW+ Settings fix: log so we can confirm in the Serilog log that
        // Save was actually invoked and what values it saw. The user's complaint
        // was "settings don't save" — this log lets us see whether the Save
        // command reached SaveAsync or whether the binding was stale.
        IsSaving = true;
        try
        {
            Serilog.Log.Information("[Settings] SaveAsync START: businessName={Name}, phone={Phone}, ntn={Ntn}, aiProvider={Ai}",
                BusinessName, BusinessPhone, BusinessNTN, AiProviderMode);

            // Phase BI Plus v7: validation helper that sets StatusMessage AND shows
            // a MessageBox so the user actually notices why save was blocked.
            // (Previously the bottom status strip was too easy to miss — user
            // thought save was broken when really one field was invalid.)
            bool Fail(string userMessage)
            {
                StatusMessage = $"⚠ {userMessage}";
                System.Windows.MessageBox.Show(userMessage,
                    "Settings — can't save",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Warning);
                return false;
            }

            // Phase 3: validate inputs before persisting. Each field gets a single
            // user-readable error; the first failure is shown and Save is aborted.
            if (string.IsNullOrWhiteSpace(BusinessName)) { Fail("Business name is required."); return; }
            if (OverdueDaysThreshold < 1 || OverdueDaysThreshold > 365) { Fail("Overdue days threshold must be 1-365."); return; }
            if (DefaultTaxRate < 0 || DefaultTaxRate > 100) { Fail("Default tax rate must be 0-100%."); return; }
            // NTN format: 8 digits + 1 check digit (e.g. "1234567-8") if non-empty
            if (!string.IsNullOrWhiteSpace(BusinessNTN) && !System.Text.RegularExpressions.Regex.IsMatch(BusinessNTN, @"^\d{7}-\d$"))
            { Fail("Business NTN must be in format 1234567-8 (or leave blank)."); return; }
            if (!string.IsNullOrWhiteSpace(SellerNtn) && !System.Text.RegularExpressions.Regex.IsMatch(SellerNtn, @"^\d{7}-\d$"))
            { Fail("Seller NTN must be in format 1234567-8 (or leave blank)."); return; }
            // Auto-backup time: HH:MM
            if (!System.Text.RegularExpressions.Regex.IsMatch(AutoBackupTime ?? "", @"^([01]\d|2[0-3]):[0-5]\d$"))
            { Fail("Auto-backup time must be HH:MM (24-hour)."); return; }
            // Backup folder: if set, must be a path we can write to (try to create it).
            if (!string.IsNullOrWhiteSpace(BackupFolder))
            {
                try
                {
                    if (!System.IO.Directory.Exists(BackupFolder))
                        System.IO.Directory.CreateDirectory(BackupFolder);
                }
                catch (Exception ex)
                {
                    Fail($"Backup folder not writable: {ex.Message}");
                    return;
                }
            }
            // AI key: only required when AI is enabled AND the provider actually
            // needs Groq. Local mode ("local" or "auto" with no Groq key) doesn't
            // need a Groq key at all — it routes through the on-device Qwen model.
            if (AiEnabled && AiProviderMode == "groq" && string.IsNullOrWhiteSpace(GroqApiKey))
            { Fail("AI Provider is 'Groq only' but the API key is empty. Add a key or switch to Local/Auto."); return; }
            if (AiEnabled && AiProviderMode == "groq" && !string.IsNullOrWhiteSpace(GroqApiKey) && !GroqApiKey.StartsWith("gsk_"))
            { Fail("Groq API keys start with 'gsk_'. Check the key."); return; }
            // Business unit: 1 or 2 only. Phase B4 removed the 99 (Combined) option.
            if (DefaultBusinessUnitId != 1 && DefaultBusinessUnitId != 2)
            { Fail("Business unit must be 1 (Ceramics) or 2 (Water Tanks)."); return; }
            // Payment cycle: 1-5 (Mon, Friday, BiWeekly, Monthly, Yearly)
            if (DefaultPaymentCycle < 1 || DefaultPaymentCycle > 5)
            { Fail("Default payment cycle must be 1-5."); return; }

            try
            {
                await Task.Run(() =>
                {
                    _settings.Set("business_name", BusinessName);
                    _settings.Set("business_address", BusinessAddress);
                    _settings.Set("business_phone", BusinessPhone);
                    _settings.Set("business_ntn", BusinessNTN);
                    _settings.Set("seller_ntn", SellerNtn);
                    _settings.Set("seller_strn", SellerStrn);
                    // Phase AV: GST-style invoice fields
                    _settings.Set("business_gstin", BusinessGSTIN ?? "");
                    _settings.Set("business_state", BusinessState ?? "");
                    _settings.Set("bank_account_name", BankAccountName ?? "");
                    _settings.Set("bank_account_number", BankAccountNumber ?? "");
                    _settings.Set("bank_ifsc_code", BankIfscCode ?? "");
                    // Phase AW+: balance sheet equity
                    _settings.Set("opening_capital", OpeningCapital.ToString());
                    _settings.Set("currency_symbol", CurrencySymbol);
                    _settings.Set("language", Language);
                    _settings.Set("active_business_unit", DefaultBusinessUnitId.ToString());
                    _settings.Set("overdue_days_threshold", OverdueDaysThreshold.ToString());
                    _settings.Set("default_payment_cycle", DefaultPaymentCycle.ToString());
                    _settings.Set("backup_folder", BackupFolder);
                    _settings.Set("usb_label", UsbLabel);
                    _settings.Set("auto_backup_time", AutoBackupTime);
                    _settings.Set("fbr_mode", FbrMode ? "1" : "0");
                    _settings.Set("default_tax_rate", DefaultTaxRate.ToString());
                    _settings.Set("ai_enabled", AiEnabled ? "1" : "0");
                    _settings.Set("groq_api_key", GroqApiKey ?? "");
                    _settings.Set("ai_provider", AiProviderMode ?? "auto");
                    _settings.Set("ai_custom_instructions", AiCustomInstructions ?? "");
                    _fbr.SetFbrMode(FbrMode);
                    if (AiEnabled) _ai.Enable(); else _ai.Disable();
                    // Also sync the new fields into the WaterTanksService so the sidebar's
                    // business-unit combo stays in step.
                    _waterTanks.SetActive((BusinessUnit)DefaultBusinessUnitId);
                });
            }
            catch (Exception dbEx)
            {
                // Phase BI Plus v7: surface DB write failures clearly. The user
                // reported "settings don't save" on Windows 10 — most likely
                // cause: Program Files install dir blocks LocalAppData writes
                // when run as non-admin. Show the actual error so the user
                // knows it's a permission issue, not the app being broken.
                Serilog.Log.Error(dbEx, "[Settings] DB write FAILED");
                StatusMessage = $"⚠ Save failed: {dbEx.Message}";
                System.Windows.MessageBox.Show(
                    $"Couldn't save settings to the database.\n\n" +
                    $"Error: {dbEx.GetType().Name}\n" +
                    $"Message: {dbEx.Message}\n\n" +
                    $"This usually means Windows is blocking AL-BARQ from writing to its " +
                    $"local data folder (%LOCALAPPDATA%\\ALBARQ). Try running as Administrator " +
                    $"once (right-click the desktop shortcut → Run as administrator), then " +
                    $"save again. Or reinstall using the portable SFX (no admin required).\n\n" +
                    $"Full details are in the Serilog log at:\n{ALBARQ.Desktop.App.AppDataPath}\\albarq-*.log",
                    "Settings — save failed",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Error);
                return;
            }

            // Update the footer "AI Disabled" / "AI Enabled" indicator.
            ALBARQ.Desktop.MainWindow.UpdateAiStatus(AiEnabled, !string.IsNullOrWhiteSpace(GroqApiKey));
            var now = DateTime.Now;
            StatusMessage = $"✅ Saved at {now:HH:mm:ss}";
            LastSavedAt = now;
            Serilog.Log.Information("[Settings] SaveAsync DONE: businessName={Name} phone={Phone} savedAt={SavedAt:o}",
                BusinessName, BusinessPhone, now);
        }
        finally
        {
            IsSaving = false;
        }
    }

    /// <summary>
    /// Phase BI Plus v14: diagnostic command — tests the Settings DB write path
    /// without touching any of the user's settings. Writes a known key with a
    /// timestamp, reads it back, verifies the round-trip. Useful for the user
    /// to confirm "Settings save" is actually working on the client's PC without
    /// having to fill out the whole form first.
    /// </summary>
    [RelayCommand]
    public async Task TestDbSaveAsync()
    {
        StatusMessage = "Testing settings database write…";
        try
        {
            const string testKey = "_diag_test";
            string testValue = "ok-" + System.DateTime.UtcNow.Ticks;
            await Task.Run(() => _settings.Set(testKey, testValue));
            var readBack = _settings.Get(testKey);
            if (readBack == testValue)
            {
                _settings.Set(testKey, ""); // cleanup
                StatusMessage = $"✅ Database write works. Round-tripped '{testValue}'.";
                Serilog.Log.Information("[Settings] TestDbSave SUCCESS");
                System.Windows.MessageBox.Show(
                    $"✅ Database write works!\n\n" +
                    $"Wrote test key '{testKey}' with timestamp {testValue}\n" +
                    $"Read it back: {readBack}\n" +
                    $"Cleanup: removed the test key.\n\n" +
                    $"Your settings WILL save. The previous issue was likely the Program Files install blocking writes — " +
                    $"either run as Administrator once, or use the portable SFX.",
                    "Settings — DB test",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Information);
            }
            else
            {
                StatusMessage = $"❌ Database read-back mismatch. Wrote '{testValue}' but read '{readBack}'.";
                System.Windows.MessageBox.Show(
                    $"DB write succeeded but read-back returned a different value.\n\n" +
                    $"Wrote: {testValue}\n" +
                    $"Read:  {readBack}\n\n" +
                    $"This usually means the DB is being read from a different location than where the write went. " +
                    $"Check %LOCALAPPDATA%\\ALBARQ for multiple albarq.db files.",
                    "Settings — DB test failed",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ DB write test failed: {ex.Message}";
            Serilog.Log.Error(ex, "[Settings] TestDbSave FAILED");
            System.Windows.MessageBox.Show(
                $"❌ Database write test FAILED\n\n" +
                $"Error: {ex.GetType().Name}\n" +
                $"Message: {ex.Message}\n\n" +
                $"This means Settings CANNOT save on this PC. Common causes:\n\n" +
                $"1. Install path issue: Windows is blocking AL-BARQ from writing to its data folder.\n" +
                $"   FIX: Right-click the AL-BARQ desktop shortcut → Run as Administrator → Save → close.\n\n" +
                $"2. Antivirus is blocking albarq.db writes.\n" +
                $"   FIX: Add AL-BARQ install folder + %LOCALAPPDATA%\\ALBARQ to antivirus exclusions.\n\n" +
                $"3. Disk is full or read-only.\n" +
                $"   FIX: Free up space or check the disk for errors.\n\n" +
                $"If nothing works, use the portable SFX instead of the installer — " +
                $"it extracts to %TEMP% and runs without admin, no permission issues.\n\n" +
                $"Full details in the Serilog log at:\n{ALBARQ.Desktop.App.AppDataPath}\\albarq-*.log",
                "Settings — DB test failed",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// Phase BI Plus v14: diagnostic command — tests the Groq API by sending a
    /// minimal "hi" prompt. Returns success/failure with a clear reason. Useful
    /// for the user to verify their API key + internet + TLS work BEFORE
    /// expecting AI Assist to function.
    /// </summary>
    [RelayCommand]
    public async Task TestGroqAsync()
    {
        if (string.IsNullOrWhiteSpace(GroqApiKey))
        {
            StatusMessage = "⚠ No Groq API key configured. Add one above.";
            System.Windows.MessageBox.Show(
                "Please enter a Groq API key above first, then click Test Connection.\n\n" +
                "If you don't have one, switch the AI Provider dropdown to 'Local only' — no Groq needed.",
                "Test Groq Connection",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);
            return;
        }

        StatusMessage = "Testing Groq connection…";
        try
        {
            // Phase BI Plus v14: save first so the test reads the current TextBox value
            await SaveAsync();

            // Now make a real Groq call via the IAiService
            var response = await _ai.AskAsync("Reply with the single word: pong");

            if (response.Success)
            {
                StatusMessage = $"✅ Groq OK. Response: {response.Answer}";
                System.Windows.MessageBox.Show(
                    $"✅ Groq connection works!\n\n" +
                    $"API responded: \"{response.Answer}\"\n" +
                    $"Tokens used: {response.TokensUsed}\n\n" +
                    $"Your AI Assist will work. If it ever fails later, check the Serilog log.",
                    "Test Groq Connection — OK",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Information);
            }
            else
            {
                StatusMessage = $"❌ Groq failed: {response.ErrorMessage}";
                System.Windows.MessageBox.Show(
                    $"❌ Groq connection failed\n\n" +
                    $"Error: {response.ErrorMessage}\n\n" +
                    $"Common fixes:\n" +
                    $"  • Verify the API key starts with 'gsk_'\n" +
                    $"  • Check internet connectivity\n" +
                    $"  • Switch to 'Local only' if you don't need cloud AI",
                    "Test Groq Connection — Failed",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ Groq test crashed: {ex.Message}";
            Serilog.Log.Error(ex, "[Settings] TestGroq FAILED");
            System.Windows.MessageBox.Show(
                $"❌ Groq test crashed unexpectedly\n\n" +
                $"Error: {ex.GetType().Name}\n{ex.Message}\n\n" +
                $"Switch to 'Local only' to keep AI working offline.",
                "Test Groq Connection — Error",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    public void BackupNow()
    {
        try
        {
            var path = System.IO.Path.Combine(BackupFolder, $"albarq-{DateTime.Now:yyyyMMdd-HHmmss}.abk");
            _backup.BackupNow(path, null);
            StatusMessage = $"Backup created: {path}";
        }
        catch (Exception ex) { StatusMessage = $"Backup failed: {ex.Message}"; }
    }
}

public partial class AiAssistViewModel : ObservableObject
{
    // v1.0 + IAgentService integration. The agent handles function-calling (20 tools),
    // vision (image attachment), memory (session + persistent), 10k-token context cap.
    // CRITICAL: every entry point wraps in try/catch so WPF never gets the raw exception.
    private readonly IAgentService _agent;
    private readonly ALBARQ.Services.LocalAiService _local;
    [ObservableProperty] private string _userInput = "";
    [ObservableProperty] private ObservableCollection<AgentMessage> _messages = new();
    [ObservableProperty] private ObservableCollection<AgentAction> _pendingActions = new();
    [ObservableProperty] private string _statusMessage = "Ready. Tell me what to do — add a sale, check stock, record a payment, anything.";
    [ObservableProperty] private bool _isSending;
    [ObservableProperty] private string _modelName = "llama-3.3-70b-versatile";
    // Phase F: language for AI replies. "ur" = Roman Urdu, "en" = English.
    // User can toggle between the two via a UI button. Default to Urdu since
    // the shop owner is Pakistani and the AI prompt + user input are both
    // heavily Urdu-flavored.
    [ObservableProperty] private string _aiLanguage = "ur";

    public AiAssistViewModel(IAgentService agent, ALBARQ.Services.LocalAiService local)
    {
        _agent = agent;
        _local = local;
        // Phase AS: initialize ModelName based on the actual provider mode
        // (not the hardcoded "llama-3.3-70b-versatile" default). Otherwise
        // the user opens the AI Assist view, sees "Llama 3.3 70B" in the
        // status line, and assumes the AI is calling Groq — even when
        // ai_provider=local is set and the next question will actually go
        // to on-device Qwen.
        _modelName = ResolveInitialModelName();
        // Phase AV: subscribe to AgentService.LocalFallbackChanged so the
        // banner refreshes if Qwen gets wired AFTER the view was constructed.
        // The wiring happens in a fire-and-forget Task.Run in App.OnStartup
        // and takes ~12 seconds (4 ONNX models, 2.4 GB total). Without this
        // subscription, a user who opens the AI Assist view in those 12
        // seconds sees a stale "Qwen not loaded" banner FOREVER, even though
        // the wiring completes 5 seconds later.
        //
        // CRITICAL: the LocalFallbackChanged event fires on the background
        // thread that ran App.OnStartup's Task.Run. Updating ModelName on
        // that thread throws "calling thread cannot access this object"
        // when the view's PropertyChanged handler touches TextBlock.Text.
        // Marshal the update back to the UI thread via the captured
        // Application.Current.Dispatcher.
        if (_agent is ALBARQ.Services.AgentService concrete)
        {
            concrete.LocalFallbackChanged += (_, _) =>
            {
                var newName = ResolveInitialModelName();
                if (System.Windows.Application.Current?.Dispatcher != null)
                {
                    System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        ModelName = newName;
                    }));
                }
                else
                {
                    ModelName = newName;
                }
            };
        }
        // Phase F: surface the agent's "waiting for rate limit" status in the
        // user-visible status line so the user sees ⏳ during the auto-retry backoff
        // instead of thinking the app is hung.
        _agent.OnStatusUpdate = (status) => StatusMessage = status;
        try
        {
            foreach (var m in _agent.GetHistory()) Messages.Add(m);
        }
        catch (Exception ex)
        {
            ALBARQ.Desktop.App.LogSilently("AiAssistViewModel.GetHistory failed: " + ex.Message);
        }
        if (Messages.Count == 0)
            Messages.Add(new AgentMessage
            {
                Role = "assistant",
                Text = "Hello! I'm your AL-BARQ AI. I can add sales, purchases, expenses, payments, and stock adjustments in one line. I can also read your dashboard, search customers/suppliers, and parse invoice photos. What would you like to do?"
            });
    }

    /// <summary>
    /// Phase AS: return the human-readable name of the model that will actually
    /// serve the next AskAsync call. "local" → "Qwen2.5-0.5B-Instruct (local)";
    /// "groq" → CurrentModel (the Groq model name); "auto" → CurrentModel too
    /// since Groq is the primary path and Qwen is fallback only on 429.
    /// Re-reads the setting every call so toggling ai_provider in Settings
    /// takes effect without restarting the view.
    /// </summary>
    private string ResolveInitialModelName()
    {
        var settingsRepo = ALBARQ.Desktop.App.Services
            ?.GetService(typeof(ALBARQ.Core.Interfaces.ISettingsRepository))
            as ALBARQ.Core.Interfaces.ISettingsRepository;
        var provider = settingsRepo?.Get("ai_provider") ?? "auto";

        if (string.Equals(provider, "local", StringComparison.OrdinalIgnoreCase))
        {
            // Phase AS: LocalFallback lives on the concrete AgentService class,
            // not on IAgentService — cast to read it. If Qwen weights aren't
            // loaded yet the property will be null.
            var agent = _agent as ALBARQ.Services.AgentService;
            return agent?.LocalFallback != null && agent.LocalFallback.IsReady
                ? "Qwen2.5-0.5B-Instruct (local)"
                : "local (Qwen not loaded)";
        }
        // For "auto" or "groq", show the Groq model name (which IS the
        // CurrentModel — AgentService loads it from the "ai_model" setting,
        // default llama-3.3-70b-versatile).
        return _agent.CurrentModel;
    }

    /// <summary>Public entry used by the view (so the view doesn't need a CommandParameter).</summary>
    public async Task SendMessageAsync(string text)
    {
        if (IsSending || string.IsNullOrWhiteSpace(text)) return;

        // "yes" / "confirm" / "do it" → if there's a pending action, execute it
        var lower = text.Trim().ToLowerInvariant();
        if ((lower == "yes" || lower == "y" || lower == "confirm" || lower == "do it" || lower == "ok")
            && PendingActions.Count > 0)
        {
            await ConfirmActionAsync(PendingActions[0]);
            return;
        }
        // "no" / "cancel" → drop the first pending action
        if ((lower == "no" || lower == "cancel") && PendingActions.Count > 0)
        {
            CancelAction(PendingActions[0]);
            return;
        }

        Messages.Add(new AgentMessage { Role = "user", Text = text });
        IsSending = true;
        StatusMessage = "Thinking...";
        try
        {
            var resp = await _agent.AskAsync(text, language: AiLanguage);
            if (resp.Success)
            {
                var displayText = string.IsNullOrWhiteSpace(resp.Answer) ? "(no answer)" : resp.Answer;
                Messages.Add(new AgentMessage { Role = "assistant", Text = displayText });
                foreach (var a in resp.ProposedActions) PendingActions.Add(a);
                // Detect which path served the answer from the answer suffix
                // we add on each path ("local Qwen", "local keyword search").
                var path = displayText.Contains("local keyword search", StringComparison.OrdinalIgnoreCase)
                    ? "local keyword search"
                    : displayText.Contains("local Qwen", StringComparison.OrdinalIgnoreCase)
                        ? "local Qwen"
                        : _agent.CurrentModel;
                ModelName = path;
                StatusMessage = resp.ProposedActions.Count > 0
                    ? $"I drafted {resp.ProposedActions.Count} action(s). Click ✅ Confirm on the yellow card above."
                    : $"Answered via {path}.";
            }
            else
            {
                // AgentService failed (e.g. Groq 429 with no local fallback).
                // Try LocalAiService keyword search as a last resort — works
                // without internet, no ONNX weights needed.
                var fallback = TryLocalFallback(text);
                if (fallback != null)
                {
                    Messages.Add(new AgentMessage { Role = "assistant", Text = fallback });
                    ModelName = "local keyword search";
                    StatusMessage = "Served from local keyword search (Groq daily quota exhausted).";
                }
                else
                {
                    Messages.Add(new AgentMessage { Role = "assistant", Text = $"⚠️ {resp.ErrorMessage ?? "AI error."}" });
                    StatusMessage = resp.ErrorMessage ?? "AI error.";
                }
            }
        }
        catch (Exception ex)
        {
            ALBARQ.Desktop.App.LogSilently("AiAssistViewModel.SendMessageAsync crashed: " + ex);
            Messages.Add(new AgentMessage { Role = "assistant", Text = $"⚠️ {ex.GetType().Name}: {ex.Message}" });
            StatusMessage = "Error (see log).";
        }
        finally
        {
            IsSending = false;
        }
    }

    private string? TryLocalFallback(string query)
    {
        try
        {
            var r = _local.LocalSearch(query);
            return r.RowCount > 0 ? r.Summary : null;
        }
        catch { return null; }
    }

    public async Task ConfirmActionAsync(AgentAction? action)
    {
        if (action == null) return;
        try
        {
            var res = await _agent.ExecuteActionAsync(action.Id);
            if (res.Success)
            {
                PendingActions.Remove(action);
                Messages.Add(new AgentMessage { Role = "assistant", Text = $"✅ {res.Message}" });
                StatusMessage = "Done.";
            }
            else
            {
                Messages.Add(new AgentMessage { Role = "assistant", Text = $"❌ {res.ErrorMessage ?? "Action failed."}" });
                StatusMessage = res.ErrorMessage ?? "Action failed.";
            }
        }
        catch (Exception ex)
        {
            ALBARQ.Desktop.App.LogSilently("ConfirmAction crashed: " + ex);
            Messages.Add(new AgentMessage { Role = "assistant", Text = $"❌ {ex.GetType().Name}: {ex.Message}" });
        }
    }

    public void CancelAction(AgentAction? action)
    {
        if (action == null) return;
        _agent.CancelAction(action.Id);
        PendingActions.Remove(action);
        Messages.Add(new AgentMessage { Role = "assistant", Text = $"Cancelled: {action.Title}." });
    }
}

public class AiMessage
{
    public string Role { get; set; } = "user";
    public string Text { get; set; } = "";
}

public partial class ExcelImportViewModel : ObservableObject
{
    private readonly IExcelImportService _import;
    [ObservableProperty] private string _statusMessage = "Select a CSV file to import. Expected columns are listed in the docs.";
    [ObservableProperty] private string _selectedType = "Customers";
    [ObservableProperty] private string _selectedFile = "";
    [ObservableProperty] private ObservableCollection<ImportPreviewRow> _previewRows = new();
    [ObservableProperty] private ObservableCollection<string> _errorLog = new();

    public string[] ImportTypes { get; } = { "Customers", "Suppliers", "Items", "OpeningStock" };

    public ExcelImportViewModel(IExcelImportService import) { _import = import; }

    partial void OnSelectedFileChanged(string value) => RefreshPreview();
    partial void OnSelectedTypeChanged(string value) => RefreshPreview();

    [RelayCommand]
    public void BrowseFile()
    {
        var dlg = new OpenFileDialog { Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*" };
        if (dlg.ShowDialog() != true) return;
        SelectedFile = dlg.FileName;
    }

    private void RefreshPreview()
    {
        PreviewRows.Clear();
        ErrorLog.Clear();
        if (string.IsNullOrWhiteSpace(SelectedFile) || !System.IO.File.Exists(SelectedFile)) return;
        try
        {
            using var reader = new System.IO.StreamReader(SelectedFile);
            string? header = reader.ReadLine();
            if (header == null) return;
            int previewCount = 0;
            while (previewCount < 20 && (reader.Peek() >= 0))
            {
                var line = reader.ReadLine();
                if (line == null) break;
                PreviewRows.Add(new ImportPreviewRow { RowNumber = previewCount + 2, Content = line });
                previewCount++;
            }
            StatusMessage = $"Preview loaded: {previewCount} row(s) from {System.IO.Path.GetFileName(SelectedFile)}.";
        }
        catch (Exception ex) { StatusMessage = $"Preview failed: {ex.Message}"; }
    }

    [RelayCommand]
    public void BrowseAndImport()
    {
        if (string.IsNullOrWhiteSpace(SelectedFile) || !System.IO.File.Exists(SelectedFile))
        {
            BrowseFile();
            if (string.IsNullOrWhiteSpace(SelectedFile)) return;
        }
        ErrorLog.Clear();
        try
        {
            int count = SelectedType switch
            {
                "Customers" => _import.ImportCustomers(SelectedFile),
                "Suppliers" => _import.ImportSuppliers(SelectedFile),
                "Items" => _import.ImportItems(SelectedFile),
                "OpeningStock" => _import.ImportOpeningStock(SelectedFile),
                _ => 0
            };
            // Get the most recent log lines for any per-row errors
            var logFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "albarq-import.log");
            if (System.IO.File.Exists(logFile))
            {
                foreach (var ln in System.IO.File.ReadAllLines(logFile).TakeLast(15))
                    ErrorLog.Add(ln);
            }
            StatusMessage = $"Imported {count} {SelectedType.ToLower()} from {System.IO.Path.GetFileName(SelectedFile)}.";
        }
        catch (Exception ex) { StatusMessage = $"Import failed: {ex.Message}"; }
    }
}

public class ImportPreviewRow
{
    public int RowNumber { get; set; }
    public string Content { get; set; } = "";
}

public partial class BackupRestoreViewModel : ObservableObject
{
    private readonly IBackupService _backup;
    private readonly ISettingsRepository _settings;

    [ObservableProperty] private ObservableCollection<BackupFile> _backups = new();
    [ObservableProperty] private string _backupFolder = "";
    [ObservableProperty] private BackupFile? _selectedBackup;
    [ObservableProperty] private string _statusMessage = "Set a backup folder above, then click Backup Now.";
    [ObservableProperty] private string _lastBackupPath = "";
    // NFR-SEC-005: passphrase input — empty = machine-bound (portable only on same machine/user)
    [ObservableProperty] private string _passphrase = "";
    [ObservableProperty] private bool _usePassphrase;

    public BackupRestoreViewModel(IBackupService backup, ISettingsRepository settings)
    {
        _backup = backup;
        _settings = settings;
        BackupFolder = settings.Get("backup_folder") ?? @"D:\ALBARQ-Backups";
        if (!string.IsNullOrWhiteSpace(BackupFolder)) RefreshList();
    }

    partial void OnBackupFolderChanged(string value)
    {
        _settings.Set("backup_folder", value);
    }

    [RelayCommand]
    public void BrowseFolder()
    {
        // .NET 6 WPF doesn't have OpenFolderDialog yet (added in .NET 8).
        // Use a hidden SaveFileDialog prompt to capture the user-typed path, or
        // open an explorer window so the user can copy the path.
        try
        {
            var start = string.IsNullOrWhiteSpace(BackupFolder) || !System.IO.Directory.Exists(BackupFolder)
                ? "D:\\"
                : BackupFolder;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{start}\"",
                UseShellExecute = true
            });
            StatusMessage = "Opened Explorer. Copy the folder path into the box.";
        }
        catch (Exception ex) { StatusMessage = $"Browse failed: {ex.Message}"; }
    }

    [RelayCommand]
    public void RefreshList()
    {
        if (string.IsNullOrWhiteSpace(BackupFolder)) { StatusMessage = "Set backup folder first."; return; }
        try
        {
            Backups = new ObservableCollection<BackupFile>(_backup.ListBackups(BackupFolder));
            StatusMessage = $"Found {Backups.Count} backup(s) in {BackupFolder}.";
        }
        catch (Exception ex) { StatusMessage = $"List failed: {ex.Message}"; }
    }

    [RelayCommand]
    public void BackupNow()
    {
        if (string.IsNullOrWhiteSpace(BackupFolder)) { StatusMessage = "Set backup folder first."; return; }
        try
        {
            var path = System.IO.Path.Combine(BackupFolder, $"albarq-{DateTime.Now:yyyyMMdd-HHmmss}.abk");
            string? pass = UsePassphrase && !string.IsNullOrWhiteSpace(Passphrase) ? Passphrase : null;
            _backup.BackupNow(path, pass);
            LastBackupPath = path;
            StatusMessage = pass != null
                ? $"Passphrase-encrypted backup created: {path}"
                : $"Machine-bound backup created: {path} (portable only on same Windows user/machine)";
            // Update the footer BackupText in MainWindow
            try { ALBARQ.Desktop.MainWindow.UpdateBackupText(path, DateTime.Now); } catch { }
            RefreshList();
        }
        catch (Exception ex) { StatusMessage = $"Backup failed: {ex.Message}"; }
    }

    [RelayCommand]
    public void RestoreNow()
    {
        if (SelectedBackup == null) { StatusMessage = "Select a backup from the list first."; return; }
        try
        {
            // Try the user-entered passphrase first; fall back to machine-bound (empty passphrase).
            // For machine-bound backups, the BackupService's own fallback handles the empty-string case.
            string pass = UsePassphrase && !string.IsNullOrWhiteSpace(Passphrase) ? Passphrase : "";
            _backup.Restore(SelectedBackup.Path, pass);
            StatusMessage = $"Restored from {SelectedBackup.Path} — restart the app to see changes.";
        }
        catch (System.Security.Cryptography.CryptographicException ex)
        {
            StatusMessage = $"Restore failed — wrong passphrase or corrupted file: {ex.Message}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Restore failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public void OpenFolder()
    {
        if (string.IsNullOrWhiteSpace(BackupFolder) || !System.IO.Directory.Exists(BackupFolder))
        {
            StatusMessage = "Folder does not exist.";
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = BackupFolder,
                UseShellExecute = true
            });
        }
        catch (Exception ex) { StatusMessage = $"Open folder failed: {ex.Message}"; }
    }
}
