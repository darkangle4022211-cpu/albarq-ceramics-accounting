using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ALBARQ.Services.Onnx;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace ALBARQ.Desktop.Views;

/// <summary>
/// Phase AC: UI for downloading + managing the local ONNX model files.
///
/// The user is non-technical and shouldn't have to run Python tooling to
/// enable local AI. This window:
///   1. Shows which of the 9 expected files are present vs missing.
///   2. Auto-downloads the small files (tokenizer.json, config.json) from
///      Hugging Face's public CDN with a progress bar.
///   3. Converts tokenizer.json → vocab.json + merges.txt on the fly.
///   4. Surfaces a copy-pasteable `optimum-cli export onnx …` command for
///      the 400 MB .onnx weights file (we don't shell out to it because
///      Python + optimum may not be installed).
///   5. Lets the user open the Models folder in Explorer so they can drag
///      the generated .onnx in.
///   6. Triggers a re-initialization of OnnxModelService + QwenTextService
///      + PaddleOcrService after the small files land, so the model is
///      usable WITHOUT a restart.
/// </summary>
public partial class LocalModelWindow : Window, INotifyPropertyChanged
{
    private readonly ModelDownloader _downloader = new();
    private CancellationTokenSource? _activeDownloadCts;
    private string _currentFileLabel = "Idle.";
    private string _currentProgressLabel = "";
    private double _currentProgress;

    public ObservableCollection<ModelFileRow> Files { get; } = new();

    public string CurrentFileLabel
    {
        get => _currentFileLabel;
        set { _currentFileLabel = value; OnPropertyChanged(); }
    }
    public string CurrentProgressLabel
    {
        get => _currentProgressLabel;
        set { _currentProgressLabel = value; OnPropertyChanged(); }
    }
    public double CurrentProgress
    {
        get => _currentProgress;
        set { _currentProgress = value; OnPropertyChanged(); }
    }

    public LocalModelWindow()
    {
        InitializeComponent();
        DataContext = this;
        FolderPathLabel.Text = "Folder: " + OnnxModelPaths.ModelsDirectory;
        RefreshFileList();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>Re-scan ./Models/ and rebuild the file list with fresh status icons.</summary>
    private void RefreshFileList()
    {
        Files.Clear();
        var modelDir = OnnxModelPaths.ModelsDirectory;

        // Group 1: PaddleOCR (auto-download not implemented — bigger build, less common ask)
        Files.Add(MakeRow(OnnxModelPaths.PaddleDetectionFileName, "PaddleOCR text detection (~50 MB) — OCR scanner", modelDir));
        Files.Add(MakeRow(OnnxModelPaths.PaddleRecognitionEnFileName, "PaddleOCR English text recognition (~13 MB)", modelDir));
        Files.Add(MakeRow(OnnxModelPaths.PaddleRecognitionUrFileName, "PaddleOCR Urdu/Arabic text recognition (~13 MB)", modelDir));
        Files.Add(MakeRow(OnnxModelPaths.PaddleDictEnFileName, "English character dictionary (~30 KB)", modelDir));
        Files.Add(MakeRow(OnnxModelPaths.PaddleDictUrFileName, "Urdu character dictionary (~30 KB)", modelDir));

        // Group 2: Qwen (the one the user actually wants — auto-downloadable for small files)
        Files.Add(MakeRow(OnnxModelPaths.QwenVocabFileName, "Qwen vocab.json (~2.8 MB) — auto-downloaded", modelDir));
        Files.Add(MakeRow(OnnxModelPaths.QwenMergesFileName, "Qwen merges.txt (~1.7 MB) — auto-downloaded", modelDir));
        Files.Add(MakeRow(OnnxModelPaths.QwenConfigFileName, "Qwen model config (~1 KB) — auto-downloaded", modelDir));
        Files.Add(MakeRow(OnnxModelPaths.QwenModelFileName, "⚠ Qwen ONNX model.onnx (~2.4 GB FP16) — generated via 'Generate Weights' button", modelDir));
        Files.Add(MakeRow(OnnxModelPaths.QwenModelDataFileName, "⚠ Qwen ONNX model.onnx_data (2.4 GB) — paired with model.onnx", modelDir));

        // Update size + status label
        long total = 0;
        int present = 0;
        foreach (var row in Files)
        {
            if (row.Present) { present++; total += row.SizeBytes; }
        }
        TotalSizeLabel.Text = $"Present: {present} / {Files.Count} files ({total / 1024.0 / 1024.0:F1} MB on disk)";
        if (present == Files.Count)
        {
            StatusLabel.Text = "✓ All model files present. Local AI is ready.";
            StatusLabel.Foreground = System.Windows.Media.Brushes.Green;
        }
        else if (present == 0)
        {
            StatusLabel.Text = "No model files downloaded yet. Click 'Download Small Files' to start.";
            StatusLabel.Foreground = System.Windows.Media.Brushes.DarkOrange;
        }
        else
        {
            StatusLabel.Text = $"Partial setup — {present} of {Files.Count} files present. Finish the missing ones above.";
            StatusLabel.Foreground = System.Windows.Media.Brushes.DarkOrange;
        }
    }

    private static ModelFileRow MakeRow(string fileName, string description, string modelDir)
    {
        var full = Path.Combine(modelDir, fileName);
        bool present = File.Exists(full);
        long size = present ? new FileInfo(full).Length : 0;
        return new ModelFileRow
        {
            FileName = fileName,
            Description = description,
            StatusIcon = present ? "✓" : "✗",
            SizeBytes = size,
            SizeText = present
                ? $"{size / 1024.0 / 1024.0:F1} MB"
                : "missing",
        };
    }

    /// <summary>Download all Qwen small files (tokenizer.json, config.json) + derive vocab/merges.</summary>
    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if (_activeDownloadCts != null)
        {
            // Cancel the active download
            _activeDownloadCts.Cancel();
            return;
        }

        DownloadBtn.Content = "⏳ Downloading… (click to cancel)";
        DownloadBtn.IsEnabled = true;
        CopyCmdBtn.IsEnabled = false;
        OpenHFPageBtn.IsEnabled = false;
        RefreshBtn.IsEnabled = false;

        _activeDownloadCts = new CancellationTokenSource();
        var ct = _activeDownloadCts.Token;

        var progress = new Progress<DownloadProgress>(p =>
        {
            CurrentFileLabel = $"Downloading {p.FileName}…";
            CurrentProgressLabel = p.Formatted;
            CurrentProgress = p.Fraction;
        });

        try
        {
            Directory.CreateDirectory(OnnxModelPaths.ModelsDirectory);
            var results = await _downloader.DownloadAllSmallFilesAsync(progress, ct);
            foreach (var r in results)
            {
                if (r.Success)
                    Log.Information("LocalModelWindow: downloaded {File} ({Note})", r.FileName, r.ErrorMessage ?? "ok");
                else
                    Log.Warning("LocalModelWindow: failed to download {File}: {Error}", r.FileName, r.ErrorMessage);
            }

            var failed = results.Where(r => !r.Success).ToList();
            if (failed.Count == 0)
            {
                CurrentFileLabel = "✓ Download complete.";
                CurrentProgressLabel = "";
                CurrentProgress = 1.0;
                StatusLabel.Text = "✓ Qwen tokenizer files ready. Run the optimum-cli command to add the 400 MB .onnx weights, then click Refresh.";
                StatusLabel.Foreground = System.Windows.Media.Brushes.Green;
            }
            else
            {
                CurrentFileLabel = $"✗ {failed.Count} file(s) failed.";
                CurrentProgressLabel = "";
                StatusLabel.Text = "Download failed for: " + string.Join(", ", failed.Select(f => f.FileName)) +
                                    ". Check your internet connection and try again.";
                StatusLabel.Foreground = System.Windows.Media.Brushes.Red;
            }

            // After the small files land, try to re-initialize ONNX sessions.
            // The big .onnx is still missing so Qwen won't fully come online,
            // but at least the vocab/merges are pre-validated and the
            // validator can show a precise "missing qwen2.5-0.5b-instruct.onnx"
            // message instead of the generic 9-file list.
            await TryReinitializeOnnxAsync();
            RefreshFileList();
        }
        catch (OperationCanceledException)
        {
            CurrentFileLabel = "Download cancelled.";
            CurrentProgressLabel = "";
            CurrentProgress = 0;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "LocalModelWindow: download threw");
            CurrentFileLabel = "✗ Error: " + ex.Message;
            StatusLabel.Text = "Download error. See Serilog log for details.";
            StatusLabel.Foreground = System.Windows.Media.Brushes.Red;
        }
        finally
        {
            _activeDownloadCts?.Dispose();
            _activeDownloadCts = null;
            DownloadBtn.Content = "⬇ Download Small Files (auto)";
            CopyCmdBtn.IsEnabled = true;
            OpenHFPageBtn.IsEnabled = true;
            RefreshBtn.IsEnabled = true;
        }
    }

    /// <summary>Copy the optimum-cli export command to the clipboard so the user can paste it in PowerShell.</summary>
    private void CopyCommand_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var cmd = ModelDownloader.GetOptimumCliCommand();
            Clipboard.SetText(cmd);
            StatusLabel.Text = "📋 Command copied to clipboard. Open PowerShell, paste, run, then drag the resulting model.onnx into the Models folder.";
            StatusLabel.Foreground = System.Windows.Media.Brushes.DarkCyan;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not copy to clipboard: " + ex.Message,
                "Clipboard error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Phase AD: one-click ONNX weights generation.
    /// Detects whether Python + optimum-cli are installed; if yes, runs
    /// `python -m optimum.exporters.onnx …` in a subprocess with live
    /// progress feedback, then moves the resulting model.onnx into
    /// ./Models/ and re-initializes ONNX. If the toolchain is missing,
    /// shows a clear install hint in a dialog (or status bar for a
    /// missing-Python case).</summary>
    private async void Generate_Click(object sender, RoutedEventArgs e)
    {
        if (_activeDownloadCts != null)
        {
            // Don't start a second long-running task while the small-files
            // download is in progress — they'd compete for the UI thread.
            MessageBox.Show(this,
                "Another download is already running. Wait for it to finish, then click Generate Weights.",
                "Busy", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        GenerateBtn.IsEnabled = false;
        DownloadBtn.IsEnabled = false;
        CopyCmdBtn.IsEnabled = false;
        OpenHFPageBtn.IsEnabled = false;
        RefreshBtn.IsEnabled = false;
        var origLabel = (string)GenerateBtn.Content;
        GenerateBtn.Content = "⏳ Detecting Python + optimum…";
        CurrentFileLabel = "Detecting toolchain…";
        CurrentProgressLabel = "";
        CurrentProgress = 0;

        // Detect toolchain synchronously (it's fast — just `python --version` etc.)
        var toolchain = _downloader.DetectToolchain();
        if (!toolchain.Ready)
        {
            // Show a dialog with the install hint — too much text for the status bar.
            var dlg = new Window
            {
                Title = "Local AI Model — Toolchain Missing",
                Width = 560, Height = 320,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                Background = System.Windows.Media.Brushes.White,
            };
            var sp = new StackPanel { Margin = new Thickness(20) };
            sp.Children.Add(new TextBlock
            {
                Text = "To generate the Qwen ONNX weights file automatically, " +
                       "your machine needs Python 3.10+ and the `optimum` package.",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                Margin = new Thickness(0, 0, 0, 12),
            });
            sp.Children.Add(new TextBlock
            {
                Text = toolchain.InstallHint ?? "Unknown error.",
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF1, 0xF5, 0xF9)),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 12),
            });
            sp.Children.Add(new TextBlock
            {
                Text = "Once Python + optimum are installed, click 'Generate Weights' again. " +
                       "Or use the 'Copy Command' button to run it manually in PowerShell.",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 11,
                Foreground = System.Windows.Media.Brushes.DarkSlateGray,
                Margin = new Thickness(0, 0, 0, 12),
            });
            var okBtn = new Button
            {
                Content = "OK",
                Width = 80, Height = 30,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            okBtn.Click += (_, _) => dlg.Close();
            sp.Children.Add(okBtn);
            dlg.Content = sp;
            dlg.ShowDialog();

            StatusLabel.Text = "Toolchain missing — see the dialog. Use 'Copy Command' to run manually.";
            StatusLabel.Foreground = System.Windows.Media.Brushes.DarkOrange;
            GenerateBtn.IsEnabled = true;
            DownloadBtn.IsEnabled = true;
            CopyCmdBtn.IsEnabled = true;
            OpenHFPageBtn.IsEnabled = true;
            RefreshBtn.IsEnabled = true;
            GenerateBtn.Content = origLabel;
            return;
        }

        // Toolchain ready — show what we found, then start the export.
        StatusLabel.Text = $"Toolchain OK: {toolchain.PythonVersion}, {toolchain.OptimumVersion}. Starting export…";
        StatusLabel.Foreground = System.Windows.Media.Brushes.DarkCyan;
        GenerateBtn.Content = "⏳ Exporting Qwen ONNX… (5-10 min)";

        _activeDownloadCts = new CancellationTokenSource();
        var ct = _activeDownloadCts.Token;
        var progress = new Progress<GenerateProgress>(p =>
        {
            // Phase AH: filter known-false-positive stderr lines. Transformers
            // emits a "torch_dtype is deprecated" FutureWarning to stderr that
            // the C# wrapper can't tell apart from real errors. Other harmless
            // lines: UserWarning about symlinks in HF cache, optimum's
            // "TracerWarning" about Python boolean tensor conversion.
            if (p.Phase == "error")
            {
                var msg = p.Message ?? "";
                if (msg.Contains("torch_dtype is deprecated") ||
                    msg.Contains("TracerWarning") ||
                    msg.Contains("huggingface_hub") && msg.Contains("symlinks") ||
                    msg.Contains("Weight deduplication"))
                {
                    // Drop these silently — they're harmless library chatter.
                    return;
                }
            }

            if (p.Phase == "done")
            {
                CurrentFileLabel = p.Message;
                CurrentProgress = 1.0;
            }
            else
            {
                CurrentFileLabel = $"[{p.Phase}] {p.Message}";
                if (p.Fraction >= 0) CurrentProgress = p.Fraction;
            }
        });

        try
        {
            var result = await _downloader.GenerateOnnxWeightsAsync(progress, ct);
            if (result.Success)
            {
                StatusLabel.Text = $"✓ Generated model.onnx ({result.SizeBytes / 1024.0 / 1024.0:F1} MB) and moved into the Models folder. Refreshing…";
                StatusLabel.Foreground = System.Windows.Media.Brushes.Green;
                CurrentFileLabel = "✓ Export complete";
                await TryReinitializeOnnxAsync();
                RefreshFileList();
            }
            else
            {
                StatusLabel.Text = "✗ Export failed: " + (result.ErrorMessage ?? "unknown error");
                StatusLabel.Foreground = System.Windows.Media.Brushes.Red;
                CurrentFileLabel = "✗ Export failed";
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "LocalModelWindow: Generate Weights threw");
            StatusLabel.Text = "✗ Error: " + ex.Message;
            StatusLabel.Foreground = System.Windows.Media.Brushes.Red;
        }
        finally
        {
            _activeDownloadCts?.Dispose();
            _activeDownloadCts = null;
            GenerateBtn.IsEnabled = true;
            DownloadBtn.IsEnabled = true;
            CopyCmdBtn.IsEnabled = true;
            OpenHFPageBtn.IsEnabled = true;
            RefreshBtn.IsEnabled = true;
            GenerateBtn.Content = origLabel;
        }
    }

    /// <summary>Open the Qwen model page on Hugging Face in the user's default browser.</summary>
    private void OpenHfPage_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ModelDownloader.OpenHuggingFaceModelPage();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not open browser: " + ex.Message,
                "Browser error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Open the ./Models/ folder in Windows Explorer (creates it if missing).</summary>
    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(OnnxModelPaths.ModelsDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = OnnxModelPaths.ModelsDirectory,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not open folder: " + ex.Message,
                "Explorer error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Re-scan the Models folder and try to re-initialize ONNX if everything is now present.</summary>
    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshFileList();
        await TryReinitializeOnnxAsync();
    }

    /// <summary>
    /// Re-initialize the ONNX sessions in place. If the .onnx weights are
    /// still missing, this is a no-op (the validator will report what's
    /// still needed). If everything is present, the new sessions are loaded
    /// and the local AI / OCR routes become active without an app restart.
    /// </summary>
    private async Task TryReinitializeOnnxAsync()
    {
        try
        {
            var onnx = App.Services.GetService<OnnxModelService>();
            if (onnx == null) return;

            // The OnnxModelService is a singleton with internal session handles.
            // Re-initialization requires disposing the old sessions first.
            // We do that by calling InitializeAsync() which is idempotent — but
            // our current implementation refuses to re-init after success. So
            // we use the lower-level approach: dispose + recreate.
            if (onnx.IsReady)
            {
                // Already initialized — nothing to do.
                return;
            }

            // If the weights are still missing, the validator will say so
            // and we don't waste time re-trying.
            var missing = OnnxModelPaths.FindMissingFiles();
            if (missing.Length > 0)
            {
                Log.Information("LocalModelWindow: {Missing} file(s) still missing, skipping ONNX init", missing.Length);
                return;
            }

            var ok = await onnx.InitializeAsync();
            if (ok)
            {
                Log.Information("LocalModelWindow: ONNX sessions re-initialized successfully after download");
                // Re-wire Qwen + PaddleOcr into AgentService / OcrService
                var qwen = App.Services.GetService<QwenTextService>();
                var ocr = App.Services.GetService<PaddleOcrService>();
                if (qwen?.IsReady == true)
                {
                    var agent = App.Services.GetService<ALBARQ.Core.Interfaces.IAgentService>() as ALBARQ.Services.AgentService;
                    agent?.GetType().GetProperty("LocalFallback")?.SetValue(agent, qwen);
                    Log.Information("LocalModelWindow: Qwen wired as AgentService local fallback");
                }
                if (ocr?.IsReady == true)
                {
                    var ocrSvc = App.Services.GetService<ALBARQ.Services.IOcrService>() as ALBARQ.Services.OcrService;
                    ocrSvc?.GetType().GetProperty("LocalFallback")?.SetValue(ocrSvc, ocr);
                    Log.Information("LocalModelWindow: PaddleOCR wired as OcrService local fallback");
                }
                StatusLabel.Text = "✓ All model files present and ONNX sessions active. Local AI is ready.";
                StatusLabel.Foreground = System.Windows.Media.Brushes.Green;
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "LocalModelWindow: ONNX re-init failed (non-fatal)");
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}

/// <summary>One row in the file list. Bound from XAML DataTemplate.</summary>
public sealed class ModelFileRow
{
    public string FileName { get; set; } = "";
    public string Description { get; set; } = "";
    public string StatusIcon { get; set; } = "✗";
    public long SizeBytes { get; set; }
    public string SizeText { get; set; } = "missing";
    public bool Present => SizeBytes > 0;
}
