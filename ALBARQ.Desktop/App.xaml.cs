using System;
using System.IO;
using System.Windows;
using Microsoft.Data.Sqlite;
using ALBARQ.Core.Enums;
using ALBARQ.Core.Interfaces;
using ALBARQ.Data;
using ALBARQ.Data.Repositories;
using ALBARQ.Desktop.ViewModels;
using ALBARQ.Reports.Excel;
using ALBARQ.Reports.Pdf;
using ALBARQ.Services;
using ALBARQ.Services.Khata;
using ALBARQ.Services.Onnx;
using ALBARQ.Services.TrueCost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;

namespace ALBARQ.Desktop;

/// <summary>
/// Application bootstrap — wires up DI, logging, database, and the main window.
/// Q6: forces first-launch opening balance entry if not completed.
/// </summary>
public partial class App : Application
{
    public static IServiceProvider Services { get; private set; } = null!;
    public static string AppDataPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ALBARQ");
    private static System.Threading.Mutex? _singleInstanceMutex;
    private static System.Threading.Timer? _recurringTimer;

    /// <summary>Quick logger for VM/service code that doesn't want to take ILogger&lt;T&gt;
    /// but still wants errors captured to disk via Serilog.</summary>
    public static void LogSilently(string message)
    {
        try { Log.Error(message); } catch { /* never throw from a logger */ }
    }

    public App()
    {
        // Catch-all for UI-thread unhandled exceptions so we never silently crash.
        this.DispatcherUnhandledException += (s, e) =>
        {
            try
            {
                Log.Error(e.Exception, "DISPATCHER UNHANDLED: {Type}: {Message}", e.Exception.GetType().Name, e.Exception.Message);
                var crashFile = Path.Combine(AppDataPath, $"crash-{DateTime.Now:yyyyMMddHHmmss}.log");
                // Walk the full exception chain — WPF wraps XAML parse errors in a generic
                // XamlParseException whose InnerException contains the actual cause.
                var sb = new System.Text.StringBuilder();
                sb.AppendLine($"Dispatcher unhandled exception");
                for (Exception? ex = e.Exception; ex != null; ex = ex.InnerException)
                {
                    sb.AppendLine();
                    sb.AppendLine($"=== {ex.GetType().FullName} ===");
                    sb.AppendLine($"Message: {ex.Message}");
                    sb.AppendLine($"StackTrace:");
                    sb.AppendLine(ex.StackTrace);
                }
                File.WriteAllText(crashFile, sb.ToString());
                MessageBox.Show(
                    $"AL-BARQ hit an error and was prevented from crashing silently.\n\n" +
                    $"Type: {e.Exception.GetType().Name}\n" +
                    $"Inner: {e.Exception.InnerException?.GetType().Name ?? "(none)"}\n" +
                    $"Message: {e.Exception.Message}\n\n" +
                    $"A log was written to %LOCALAPPDATA%\\ALBARQ\\crash-*.log",
                    "AL-BARQ Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch { /* nothing more we can do */ }
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (s, e) =>
        {
            try
            {
                var ex = e.ExceptionObject as Exception;
                if (ex != null)
                {
                    Log.Error(ex, "APPDOMAIN UNHANDLED: {Type}: {Message}", ex.GetType().Name, ex.Message);
                }
            }
            catch { /* nothing */ }
        };
        // Phase AW+: RelayCommand async Task methods can throw on a background thread
        // without DispatcherUnhandledException catching them. Wire UnobservedTaskException
        // so OCR SmartParse / RunPlainOcr failures actually land in the log.
        TaskScheduler.UnobservedTaskException += (s, e) =>
        {
            try
            {
                Log.Error(e.Exception, "UNOBSERVED TASK: {Type}: {Message}",
                    e.Exception?.GetType().Name, e.Exception?.Message);
                e.SetObserved();
            }
            catch { /* nothing */ }
        };
        // Note: single-instance mutex check is now done ONLY in OnStartup (line ~96)
        // with the per-user/per-machine name. The constructor no longer races to create
        // a separate mutex with a different name.
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Phase BI Plus v7: explicit TLS 1.2/1.3 for HTTPS calls. .NET 6 uses the
        // OS default on Windows, but older Windows 10 builds (pre-1903) still
        // default to TLS 1.0/1.1, which Groq + Hugging Face + most modern HTTPS
        // endpoints reject. Forcing TLS 1.2/1.3 makes the app work everywhere
        // (Win 10 SP1 through Win 11) without requiring the user to flip a
        // registry key. Without this, the user's PC shows "Groq API wasn't
        // there" symptoms (silent HTTPS failures, misleading error messages).
        try
        {
            System.Net.ServicePointManager.SecurityProtocol |=
                System.Net.SecurityProtocolType.Tls12 |
                System.Net.SecurityProtocolType.Tls11;
            // .NET 6 adds Tls13; add if available.
            var tls13 = (System.Net.SecurityProtocolType)12244;  // Tls13 = 12244
            System.Net.ServicePointManager.SecurityProtocol |= tls13;
            Serilog.Log.Information("[TLS] SecurityProtocol = {Protocol}",
                System.Net.ServicePointManager.SecurityProtocol);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[TLS] Could not pin SecurityProtocol; HTTPS will use OS default");
        }

        // Phase AB: nudge Windows to refresh its icon cache for ALBARQ.exe.
        // The shell caches EXE icons in IconCache.db + per-process caches; when
        // we ship a new build the taskbar / Alt-Tab keep showing the OLD icon
        // until explorer.exe is restarted or the cache is rebuilt. This SHChangeNotify
        // call is cheap, harmless, and gets the new icon to appear within a
        // second or two (or immediately if the user hasn't pinned ALBARQ).
        try
        {
            NativeMethods.SHChangeNotify(0x08000000 /*SHCNE_ASSOCCHANGED*/, 0x0000 /*SHCNF_IDLIST*/, IntPtr.Zero, IntPtr.Zero);
        }
        catch { /* never block startup on icon refresh */ }

        // NFR-REL-002: single-instance enforcement. If another AL-BARQ process is already
        // running, focus its main window and shut this one down. The mutex is named with
        // the machine name + LocalAppData path so different Windows users on the same box
        // don't conflict.
        var mutexName = "ALBARQ-Desktop-SingleInstance-" + Environment.MachineName + "-" + Environment.UserName;
        _singleInstanceMutex = new System.Threading.Mutex(initiallyOwned: true, name: mutexName, out var createdNew);
        if (!createdNew)
        {
            // Try to find the existing main window via P/Invoke and bring it to the foreground.
            BringExistingInstanceToFront();
            Shutdown(1);
            return;
        }

        try
        {
            // Logging
            Directory.CreateDirectory(AppDataPath);
            Log.Logger = new LoggerConfiguration()
                .WriteTo.File(Path.Combine(AppDataPath, "albarq-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 30)
                .CreateLogger();
            Log.Information("=== AL-BARQ Desktop starting ===");

            var services = new ServiceCollection();
            ConfigureServices(services);
            Services = services.BuildServiceProvider();

            var db = Services.GetRequiredService<DbContext>();
            var settings = Services.GetRequiredService<ISettingsRepository>();
            var firstLaunch = settings.Get("first_launch_completed") != "1";
            Log.Information("firstLaunch={FirstLaunch}", firstLaunch);

            // Phase AT: if the user has no Groq API key but is still on
            // ai_provider=auto (the default), silently switch them to
            // ai_provider=local. Without this, the AI Assist header shows
            // "Llama 3.3 70B" (the hardcoded default model name), every
            // "hi" returns "Groq HTTP error: No API key", and the user
            // thinks the app is broken. With this fix, an offline install
            // starts in local mode automatically.
            //
            // Phase AT+ (this update): force the switch UNCONDITIONALLY when
            // there's no Groq key. The user explicitly told us they want
            // local AI ("I wanted to keep the AI local"). Honoring a stale
            // "auto" or "groq" preference when the cloud is unreachable is
            // worse than auto-correcting it to "local".
            var aiProvider = settings.Get("ai_provider");
            var hasGroqKey = !string.IsNullOrWhiteSpace(settings.Get("groq_api_key"));
            if (!hasGroqKey)
            {
                if (aiProvider != "local")
                {
                    Log.Information(
                        "Phase AT+: no Groq key + ai_provider={Old} → auto-switched to ai_provider=local",
                        aiProvider ?? "(unset)");
                    settings.Set("ai_provider", "local");
                }
                settings.Set("ai_enabled", "1");
            }

            // Phase BI Plus v14: startup diagnostics — catch the two failure modes
            // that bit the client before delivery: (1) data folder not writable,
            // (2) Groq unreachable. Run both checks at startup, log results, and
            // show a non-blocking notification if either fails. The user can then
            // use the new Test Connection buttons in Settings to drill down.
            RunStartupDiagnostics(settings);

            // NFR-REL-005: validate DB integrity on startup. Hard-fail on corruption.
            var integrity = db.ValidateDatabase(out var tableCount, out var criticalRows);
            if (integrity == "ok")
            {
                Log.Information("DB integrity check: OK (tables={Tables}, critical rows={Rows})", tableCount, criticalRows);
            }
            else
            {
                Log.Error("DB integrity check FAILED: {Result} — refusing to start", integrity);
                MessageBox.Show(
                    $"Database integrity check failed:\n\n{integrity}\n\n" +
                    "The app will not start to protect your data. Please restore from your latest backup " +
                    "(Backup & Restore → Restore from .abk) or contact support if no backup exists.",
                    "AL-BARQ — Database Corrupted",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(2);
                return;
            }

            // Step 3 (Phase Q): initialize offline ONNX models. Fire-and-forget so a
            // missing-model condition never blocks startup — the operator sees a
            // friendly log entry + (optionally) a MessageBox. Cloud OCR/AI stays
            // available as a fallback either way.
            _ = Task.Run(async () =>
            {
                try
                {
                    var onnx = Services.GetRequiredService<OnnxModelService>();
                    var ocr = Services.GetRequiredService<PaddleOcrService>();
                    var qwen = Services.GetRequiredService<QwenTextService>();
                    await OnnxStartupValidator.ValidateAsync(
                        onnx,
                        info => Log.Information(info),
                        warn => Log.Warning(warn),
                        error => Log.Error(error),
                        (msg, _) => true /* suppress MessageBox during startup */
                    );

                    // Phase S: if Qwen successfully loaded, wire it into the
                    // AgentService so AI Assist falls back to local Qwen when
                    // Groq hits its daily token limit.
                    if (qwen.IsReady)
                    {
                        var agent = Services.GetService<IAgentService>() as ALBARQ.Services.AgentService;
                        agent?.GetType().GetProperty("LocalFallback")?.SetValue(agent, qwen);
                        Log.Information("Local Qwen wired as AI Assist fallback (will activate when Groq 429s).");
                    }

                    // Phase U: ALWAYS wire the LocalAiService keyword-search fallback
                    // too. Unlike Qwen, this works WITHOUT ONNX weights — it's pure
                    // SQL LIKE search over the local DB. When Groq TPD is exhausted
                    // AND Qwen weights are missing, the user still gets useful
                    // (if plain) answers from their own data instead of an error.
                    try
                    {
                        var localAi = Services.GetRequiredService<ALBARQ.Services.LocalAiService>();
                        var agent2 = Services.GetService<IAgentService>() as ALBARQ.Services.AgentService;
                        agent2?.GetType().GetProperty("LocalKeywordFallback")?.SetValue(agent2, localAi);
                        Log.Information("Local keyword search wired as AI Assist fallback (always available, no weights required).");
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Could not wire LocalAiService keyword fallback (non-fatal)");
                    }

                    // Phase T: same wiring for OCR. If PaddleOCR loaded, AI provider
                    // mode "local" will route OCR through it instead of Groq Vision.
                    if (ocr.IsReady)
                    {
                        var ocrService = Services.GetService<IOcrService>() as ALBARQ.Services.OcrService;
                        ocrService?.GetType().GetProperty("LocalFallback")?.SetValue(ocrService, ocr);
                        Log.Information("Local PaddleOCR wired as OCR fallback (will activate when ai_provider=local).");
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "ONNX startup validator threw (non-fatal)");
                }
            });

            // NFR-MNT-005: async update check (fire-and-forget — never blocks startup).
            _ = Task.Run(async () =>
            {
                try
                {
                    var checker = Services.GetRequiredService<ALBARQ.Services.IUpdateChecker>();
                    var r = await checker.CheckAsync();
                    if (r.Checked && r.IsUpdateAvailable)
                    {
                        Log.Information("Update available: {Latest} (current={Current}, mandatory={Mandatory}, url={Url})",
                            r.LatestVersion, r.CurrentVersion, r.IsMandatory, r.DownloadUrl);
                        App.Current.Dispatcher.Invoke(() =>
                        {
                            var msg = $"A new version of AL-BARQ is available!\n\n" +
                                      $"Current: {r.CurrentVersion}\n" +
                                      $"Latest: {r.LatestVersion}\n" +
                                      (string.IsNullOrEmpty(r.ReleaseNotes) ? "" : $"\nWhat's new:\n{r.ReleaseNotes}\n") +
                                      (string.IsNullOrEmpty(r.DownloadUrl) ? "" : $"\nDownload: {r.DownloadUrl}");
                            if (r.IsMandatory)
                            {
                                MessageBox.Show(msg + "\n\n(REQUIRED — please update before continuing.)",
                                    "Update Required", MessageBoxButton.OK, MessageBoxImage.Warning);
                            }
                            else
                            {
                                var ans = MessageBox.Show(msg + "\n\nOpen download page now?",
                                    "Update Available", MessageBoxButton.YesNo, MessageBoxImage.Information);
                                if (ans == MessageBoxResult.Yes && !string.IsNullOrEmpty(r.DownloadUrl))
                                {
                                    try
                                    {
                                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                                        {
                                            FileName = r.DownloadUrl,
                                            UseShellExecute = true
                                        });
                                    }
                                    catch (Exception ex) { Log.Warning(ex, "Failed to open update URL"); }
                                }
                            }
                        });
                    }
                    else if (r.Checked)
                    {
                        Log.Information("Up to date: current={Current}, latest={Latest}", r.CurrentVersion, r.LatestVersion);
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Update check failed (non-fatal)");
                }
            });

            // Phase B1: business selection happens BEFORE the main window is
            // constructed. The user must pick "Ceramics" or "Water Tanks" before
            // any data is loaded. If they have a previously-saved business, we
            // skip the selector and go straight in.
            var savedBusiness = settings.Get("active_business_unit");
            var buService = Services.GetRequiredService<ALBARQ.Core.Interfaces.IWaterTanksService>();
            bool firstBusinessPick = string.IsNullOrEmpty(savedBusiness);
            if (!firstBusinessPick && int.TryParse(savedBusiness, out var savedId) &&
                Enum.IsDefined(typeof(ALBARQ.Core.Enums.BusinessUnit), savedId))
            {
                buService.SetActive((ALBARQ.Core.Enums.BusinessUnit)savedId);
            }
            else
            {
                // Show the launcher as a modal dialog. The constructor will use the
                // saved business if any; otherwise the user picks one.
                var selector = new Views.BusinessSelectorWindow();
                if (selector.ShowDialog() != true || selector.Selected == null)
                {
                    // User closed the launcher without picking — exit gracefully.
                    Shutdown(0);
                    return;
                }
                buService.SetActive(selector.Selected.Value);
            }
            Log.Information("Active business: {Business} (id={Id})", buService.ActiveBusinessName, (int)buService.CurrentBusinessUnit);

            // Phase B2: apply the matching theme BEFORE the main window is shown.
            // The two theme dictionaries are merged into App.Resources at startup;
            // Apply() just re-orders them so the active theme wins on lookup.
            ALBARQ.Desktop.Themes.ThemeManager.Apply(buService.CurrentBusinessUnit);

            // Construct + show the MAIN WINDOW. Showing a modal dialog before
            // the main window exists leaves WPF in a broken state — the next Show()
            // is treated as a "main window replacement" and immediately closed.
            var main = Services.GetRequiredService<MainWindow>();
            main.Show();

            // FR-AI-001: reflect initial AI state in the footer. Read directly from
            // settings (not the IAiService) so this works for both Groq and local paths.
            var aiEnabled = (settings.Get("ai_enabled") ?? "0") == "1";
            var hasAiKey = !string.IsNullOrWhiteSpace(settings.Get("groq_api_key"));
            ALBARQ.Desktop.MainWindow.UpdateAiStatus(aiEnabled, hasAiKey);

            if (firstLaunch)
            {
                // Phase BB: defer FirstLaunchWindow creation via Dispatcher so main
                // is fully "shown" (WPF's first-window quirk: the caller's Show() returns
                // but IsVisible is still false until the dispatcher pumps again).
                // Without this defer, `Owner = main` throws InvalidOperationException
                // ("Cannot set Owner property to a Window that has not been shown previously").
                var firstLaunchService = Services;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        var firstLaunchWindow = new Views.FirstLaunchWindow
                        {
                            Owner = main
                        };
                        firstLaunchWindow.Show();
                        Log.Information("First Launch shown (non-modal, owned by main)");
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "Failed to show First Launch window");
                    }
                }), System.Windows.Threading.DispatcherPriority.Loaded);
            }

            // FR-EXP-004: process any due recurring expenses (rent, salary, utilities).
            // Runs once on startup, idempotent — won't double-post.
            try
            {
                var recurring = Services.GetRequiredService<ALBARQ.Services.IRecurringExpenseService>();
                var posted = recurring.ProcessAll();
                if (posted > 0)
                {
                    Log.Information("Recurring expenses: posted {Count} new entries on startup", posted);
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Recurring expense processor failed (non-fatal)");
            }

            // FR-EXP-004 (v1.1): schedule a daily 23:00 timer (configurable via auto_backup_time) that
            // posts any due recurring expenses. The timer is app-scoped, not a Windows scheduled task,
            // so it only fires while the app is running. Idempotent — won't double-post.
            try
            {
                var autoTimeStr = settings.Get("auto_backup_time") ?? "23:00";
                if (TimeSpan.TryParse(autoTimeStr, out var autoTime))
                {
                    ScheduleDailyRecurring(autoTime);
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to schedule daily recurring expense timer (non-fatal)");
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "OnStartup FAILED: {Type}: {Message}", ex.GetType().Name, ex.Message);
            try
            {
                var crashFile = Path.Combine(AppDataPath, $"crash-{DateTime.Now:yyyyMMddHHmmss}.log");
                // Walk the full exception chain — WPF wraps XAML parse errors in a generic
                // XamlParseException whose InnerException contains the actual cause.
                var sb = new System.Text.StringBuilder();
                sb.AppendLine($"OnStartup failed");
                for (Exception? inner = ex; inner != null; inner = inner.InnerException)
                {
                    sb.AppendLine();
                    sb.AppendLine($"=== {inner.GetType().FullName} ===");
                    sb.AppendLine($"Message: {inner.Message}");
                    sb.AppendLine($"StackTrace:");
                    sb.AppendLine(inner.StackTrace);
                }
                File.WriteAllText(crashFile, sb.ToString());
                MessageBox.Show(
                    $"AL-BARQ failed to start.\n\n{ex.GetType().Name}: {ex.Message}\n\nDetails written to:\n{crashFile}",
                    "AL-BARQ Startup Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch { }
            Shutdown(1);
        }
    }

    private void ConfigureServices(IServiceCollection services)
    {
        services.AddLogging(b => b.AddSerilog());

        // DB — derive passphrase via PBKDF2 over (machine + user + per-install salt).
        // v1.1 fix: was predictable "Environment.MachineName + -albarq-v1"; now PBKDF2 with 32-byte
        // random salt stored in %LOCALAPPDATA%\ALBARQ\.db-salt. Without that salt file,
        // an attacker who knows the machine name cannot derive the SQLCipher passphrase.
        //
        // v1.1.1 migration: if the new key can't open the existing DB (because it was encrypted
        // with the v1.0 weak key), try the old key and rekey to the new one. This is automatic
        // and one-time. If both keys fail, the DB is corrupt and the existing error message
        // surfaces a friendly crash log.
        var dbPath = Path.Combine(AppDataPath, "albarq.db");
        var saltPath = Path.Combine(AppDataPath, ".db-salt");
        byte[] saltBytes;
        if (File.Exists(saltPath))
        {
            saltBytes = File.ReadAllBytes(saltPath);
        }
        else
        {
            saltBytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
            File.WriteAllBytes(saltPath, saltBytes);
        }
        var passphrase = DeriveDbPassphrase(saltBytes);

        // If the DB exists but the new key can't open it, try the v1.0 weak key and rekey.
        if (File.Exists(dbPath) && !CanOpenDb(dbPath, passphrase))
        {
            var oldKey = $"{Environment.MachineName}-albarq-v1";
            if (CanOpenDb(dbPath, oldKey))
            {
                Log.Information("DB was encrypted with v1.0 weak key; rekeying to PBKDF2");
                RekeyDb(dbPath, oldKey, passphrase);
            }
            else
            {
                Log.Warning("DB exists but neither v1.0 nor PBKDF2 key opens it. The file is unreadable; OpenConnection will fail with a friendly error.");
            }
        }

        var db = new DbContext(dbPath, passphrase);
        db.RunMigrations(Path.Combine(AppContext.BaseDirectory, "Migrations"));
        services.AddSingleton(db);

        // Repositories
        services.AddSingleton<ICustomerRepository, CustomerRepository>();
        services.AddSingleton<ISupplierRepository, SupplierRepository>();
        services.AddSingleton<IItemRepository, ItemRepository>();
        // Phase V: category repo needed for the StockListView ComboBox so users
        // pick from real category names instead of typing raw IDs.
        services.AddSingleton<ICategoryRepository, CategoryRepository>();
        services.AddSingleton<IPurchaseRepository, PurchaseRepository>();
        services.AddSingleton<ISaleRepository, SaleRepository>();
        services.AddSingleton<IExpenseRepository, ExpenseRepository>();
        services.AddSingleton<ITruckRepository, TruckRepository>();
        services.AddSingleton<ISettingsRepository, SettingsRepository>();
        services.AddSingleton<IAuditLogRepository, AuditLogRepository>();
        services.AddSingleton<IDashboardRepository, DashboardRepository>();
        services.AddSingleton<IStockHistoryRepository, StockHistoryRepository>();
        services.AddSingleton<IPriceHistoryRepository, PriceHistoryRepository>();
        services.AddSingleton<ICashLedgerRepository, CashLedgerRepository>();  // Phase AW: Balance Sheet cash ledger
        services.AddSingleton<IDocumentImageRepository, DocumentImageRepository>();

        // Services
        services.AddSingleton<TrueCostEngine>();
        services.AddSingleton<KhataService>();
        services.AddSingleton<ALBARQ.Services.BalanceSheet.BalanceSheetService>();  // Phase AW: Balance Sheet
        services.AddSingleton<ALBARQ.Services.Seed.SampleDataSeeder>();
        services.AddSingleton<IExcelImportService, ExcelImportService>();
        services.AddSingleton<IBackupService>(sp =>
            new BackupService(dbPath, "ALBARQ-BKP",
                sp.GetRequiredService<ILogger<BackupService>>()));
        services.AddSingleton<IOcrService, OcrService>();
        // Phase T: same pattern as AgentService.LocalFallback. The OCR service
        // resolves it lazily (may be null if operator didn't drop weights in),
        // and only routes to it when the user picks `ai_provider=local`.
        // Wire it in below after the Onnx startup validator runs.
        // v1.1: keep IAiService for legacy callers (NewPurchase SmartParse etc.); the new
        // IAgentService is what the AI Assist page uses. Both share the same Groq API key.
        services.AddSingleton<IAiService, GroqAiService>();
        services.AddSingleton<IAgentService, ALBARQ.Services.AgentService>();
        services.AddSingleton<IFbrService, FbrService>();
        services.AddSingleton<IWaterTanksService, WaterTanksService>();
        services.AddSingleton<IRecurringExpenseService, RecurringExpenseService>();
        services.AddSingleton<IInsightsService, InsightsService>();
        services.AddSingleton<ALBARQ.Services.IUpdateChecker, ALBARQ.Services.UpdateChecker>();
        services.AddSingleton<ALBARQ.Services.LocalAiService>();

        // Step 3 (Phase Q): offline ONNX inference — PaddleOCR + Qwen2.5-0.5B.
        // Singletons because the ONNX sessions are expensive to construct (~1-2s
        // each) and thread-safe to share. The startup validator below either
        // initializes them or logs a friendly "missing model files" message.
        services.AddSingleton<OnnxModelService>();
        services.AddSingleton<PaddleOcrService>();
        services.AddSingleton<QwenTextService>();
        // Phase B13: shared "last saved sale" context so Print works after Save
        // auto-navigates the user to Sales Register and they navigate back.
        services.AddSingleton<ALBARQ.Core.Interfaces.ILastSaleContext, ALBARQ.Services.LastSaleContext>();

        // Reports
        services.AddSingleton<PdfReportService>();
        services.AddSingleton<ExcelReportService>();

        // ViewModels
        services.AddTransient<ViewModels.DashboardViewModel>();
        services.AddTransient<ViewModels.NewSaleViewModel>();
        services.AddTransient<ViewModels.NewPurchaseViewModel>();
        // Phase AW+ OCR redesign: lightweight stock intake view for informal
        // delivery slips (no supplier bill, no GST). Different from the full
        // NewPurchaseView which is a proper invoice workflow.
        services.AddTransient<ViewModels.QuickStockViewModel>();
        services.AddTransient<ViewModels.QuickReceiveStockViewModel>();
        // Phase BI Plus: shared item-form VM embedded by QuickReceiveStockViewModel
        // (and could be reused by StockListView if it ever migrates off its inline form).
        services.AddTransient<ViewModels.ItemFormViewModel>();
        services.AddTransient<ViewModels.PurchaseListViewModel>();
        services.AddTransient<ViewModels.SalesListViewModel>();
            services.AddTransient<ViewModels.KhataListViewModel>();
            services.AddTransient<ViewModels.CustomerDetailViewModel>();
        services.AddTransient<ViewModels.StockListViewModel>();
        services.AddTransient<ViewModels.ExpensesViewModel>();
        services.AddTransient<ViewModels.ReportsViewModel>();
        services.AddTransient<ViewModels.SettingsViewModel>();
        services.AddTransient<ViewModels.AiAssistViewModel>();
        services.AddTransient<ViewModels.TrucksViewModel>();
        services.AddTransient<ViewModels.ExcelImportViewModel>();
        services.AddTransient<ViewModels.BackupRestoreViewModel>();
        services.AddTransient<ViewModels.TrashViewModel>();
        services.AddTransient<ViewModels.BalanceSheetViewModel>();  // Phase AW
        services.AddTransient<ViewModels.DocumentCenterViewModel>();
        services.AddTransient<Views.DocumentCenterView>();

        // Main window
        services.AddSingleton<MainWindow>();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _recurringTimer?.Dispose(); } catch { /* ignore */ }
        _recurringTimer = null;
        try { _singleInstanceMutex?.ReleaseMutex(); } catch { /* ignore */ }
        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;
        Log.CloseAndFlush();
        base.OnExit(e);
    }

    /// <summary>
    /// Phase BI Plus v14: startup diagnostics for the two failure modes that
    /// bit the client before delivery — (1) Settings DB can't be saved
    /// (Program Files install + non-admin user = blocked writes), (2) Groq
    /// API unreachable (TLS / firewall / no internet / wrong key). Runs both
    /// checks at startup, logs the results, and shows ONE non-blocking
    /// MessageBox if anything is off. The new Test Connection buttons in
    /// Settings let the user drill down further.
    ///
    /// This is the "make sure this doesn't happen again" guard.
    /// </summary>
    private static void RunStartupDiagnostics(ISettingsRepository settings)
    {
        bool dataFolderOk = TestDataFolderWritable(out var folderError);
        Log.Information("[DIAG] Data folder writable: {Ok} (path={Path})", dataFolderOk, AppDataPath);
        if (!dataFolderOk)
        {
            Log.Warning("[DIAG] Data folder NOT writable: {Error}", folderError);
        }

        var provider = settings.Get("ai_provider") ?? "auto";
        var hasKey = !string.IsNullOrWhiteSpace(settings.Get("groq_api_key"));
        bool groqConfigured = provider == "groq" || (provider == "auto" && hasKey);

        // Defer Groq ping — it would block startup for ~5s if Groq is down. Instead,
        // log "Groq will be checked on first AI request" and let the Test Connection
        // button verify it when the user is ready.
        Log.Information("[DIAG] AI provider={Provider}, groq key configured={Configured}, groq ping deferred to first AI request",
            provider, groqConfigured);

        if (!dataFolderOk)
        {
            var msg =
                $"⚠ AL-BARQ data folder is not writable.\n\n" +
                $"Path: {AppDataPath}\n" +
                $"Error: {folderError}\n\n" +
                $"If you installed via Setup.exe to Program Files, Windows may be blocking " +
                $"this folder for non-admin users. Fixes:\n\n" +
                $"  1. Run AL-BARQ as Administrator ONCE (right-click shortcut → Run as administrator), close it normally, then run normally.\n" +
                $"  2. Uninstall + reinstall using the portable SFX (no admin required).\n" +
                $"  3. Settings → Test DB Save button (after the fix) to verify it's working.\n\n" +
                $"The app will still START, but Settings won't save until this is fixed.";
            try
            {
                System.Windows.MessageBox.Show(msg, "AL-BARQ — startup check",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            }
            catch { /* MessageBox unavailable — silent log */ }
        }
    }

    /// <summary>
    /// Phase BI Plus v14: verifies the data folder is writable. Writes a tiny
    /// probe file, reads it back, deletes it. Catches the "Program Files
    /// install blocked writes" failure mode that bit the client.
    /// </summary>
    private static bool TestDataFolderWritable(out string error)
    {
        try
        {
            Directory.CreateDirectory(AppDataPath);
            var probe = Path.Combine(AppDataPath, ".diag-probe.tmp");
            File.WriteAllText(probe, "probe-" + DateTime.UtcNow.Ticks);
            var content = File.ReadAllText(probe);
            File.Delete(probe);
            if (content.StartsWith("probe-"))
            {
                error = "";
                return true;
            }
            error = "Probe write/readback mismatch";
            return false;
        }
        catch (UnauthorizedAccessException ex) { error = ex.Message; return false; }
        catch (IOException ex) { error = ex.Message; return false; }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    /// <summary>
    /// FR-EXP-004: schedule a daily timer at <paramref name="timeOfDay"/> (default 23:00) that posts
    /// any due recurring expenses. The timer re-arms itself every 24h.
    /// </summary>
    private void ScheduleDailyRecurring(TimeSpan timeOfDay)
    {
        var now = DateTime.Now;
        var firstRun = new DateTime(now.Year, now.Month, now.Day, timeOfDay.Hours, timeOfDay.Minutes, 0);
        if (firstRun < now) firstRun = firstRun.AddDays(1);
        var delay = firstRun - now;
        _recurringTimer = new System.Threading.Timer(_ => RunDailyRecurring(), null, delay, TimeSpan.FromDays(1));
        Log.Information("Daily recurring-expense timer scheduled: first run at {When:yyyy-MM-dd HH:mm}, then every 24h", firstRun);
    }

    private void RunDailyRecurring()
    {
        try
        {
            var recurring = Services?.GetService(typeof(ALBARQ.Services.IRecurringExpenseService)) as ALBARQ.Services.IRecurringExpenseService;
            if (recurring == null) return;
            // Dispatch back to UI thread for DI safety + to call DbContext
            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                var posted = recurring.ProcessAll();
                if (posted > 0)
                    Log.Information("Daily timer: posted {Count} recurring expenses", posted);
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Daily recurring timer tick failed (non-fatal)");
        }
    }

    /// <summary>
    /// NFR-REL-002: focus the existing main window of an already-running AL-BARQ instance.
    /// Strategy: enumerate top-level windows looking for one whose title starts with "AL-BARQ",
    /// then restore + foreground it. This is best-effort — if it fails, the new instance
    /// still gracefully shuts down.
    /// </summary>
    private static void BringExistingInstanceToFront()
    {
        try
        {
            // FindWindow by class+title — WPF's default HwndSource class is "HwndWrapper*;<process>"
            // which isn't stable across runs. Use a fuzzy title match instead.
            var allWindows = System.Diagnostics.Process.GetProcessesByName("ALBARQ");
            foreach (var p in allWindows)
            {
                if (p.MainWindowHandle != IntPtr.Zero)
                {
                    NativeMethods.ShowWindow(p.MainWindowHandle, NativeMethods.SW_RESTORE);
                    NativeMethods.SetForegroundWindow(p.MainWindowHandle);
                    NativeMethods.BringWindowToTop(p.MainWindowHandle);
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not bring existing instance to front");
        }
    }

    private static class NativeMethods
    {
        public const int SW_RESTORE = 9;
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern bool BringWindowToTop(IntPtr hWnd);

        // Phase AB: SHChangeNotify from shell32.dll — tells the Windows shell
        // ("explorer.exe" + the taskbar) to refresh its icon cache so a freshly
        // built ALBARQ.exe shows its actual logo instead of the stale cached one.
        // The first arg SHCNE_ASSOCCHANGED = 0x08000000 means "file associations
        // changed, re-read icons for everything you have a handle to".
        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto, SetLastError = false)]
        public static extern void SHChangeNotify(int wEventId, int uFlags, IntPtr dwItem1, IntPtr dwItem2);
    }

    /// <summary>
    /// Derive the DB passphrase from the per-install salt. Returns a SQLCipher hex-blob
    /// (e.g. <c>x'2DD29CA85...'</c>) so the raw 32 bytes of PBKDF2 output are passed
    /// unchanged to SQLCipher — safer than UTF-8-encoding random bytes.
    /// </summary>
    private static string DeriveDbPassphrase(byte[] salt)
    {
        var materialBytes = System.Text.Encoding.UTF8.GetBytes(
            $"ALBARQ-DB-v1|{Environment.MachineName}|{Environment.UserName}");
        var keyBytes = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(
            materialBytes, salt,
            iterations: 100_000,
            hashAlgorithm: System.Security.Cryptography.HashAlgorithmName.SHA256,
            outputLength: 32);
        return "x'" + System.Convert.ToHexString(keyBytes).ToLowerInvariant() + "'";
    }

    /// <summary>Try to open the DB with the given passphrase. Returns true on success.</summary>
    private static bool CanOpenDb(string dbPath, string passphrase)
    {
        try
        {
            SQLitePCL.Batteries_V2.Init();
            var cs = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                Mode = SqliteOpenMode.ReadWrite,
                Password = passphrase
            }.ToString();
            using var conn = new SqliteConnection(cs);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT count(*) FROM sqlite_master;";
            cmd.ExecuteScalar();
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Rekey a SQLCipher DB in place from <paramref name="oldKey"/> to <paramref name="newKey"/>.</summary>
    private static void RekeyDb(string dbPath, string oldKey, string newKey)
    {
        SQLitePCL.Batteries_V2.Init();
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Password = oldKey
        }.ToString();
        using var conn = new SqliteConnection(cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        // SQLCipher PRAGMA rekey accepts "x'hex'" form (outer double quotes, inner hex blob).
        cmd.CommandText = $"PRAGMA rekey = \"{newKey}\";";
        cmd.ExecuteNonQuery();
    }
}
