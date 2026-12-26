using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Windows;
using ALBARQ.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace ALBARQ.Desktop.ViewModels;

/// <summary>
/// Phase AW+ OCR redesign — Snap → Review Queue → Done.
/// Replaces the single-image flow with a batch queue that processes a pile of
/// Urdu parchi slips without blocking the UI. The shop owner drops 5-20 images
/// at once, walks through the queue reviewing each result side-by-side with
/// the original image, edits OCR mistakes inline, and approves / skips each row
/// in turn. Approved rows can be batch-routed to New Sale / New Purchase.
///
/// The async processing pipeline uses a <see cref="Channel{T}"/> so the
/// producer (the user's attach/drop event) can keep adding items while the
/// consumer (the OCR worker) processes one at a time. This keeps PaddleOCR
/// memory usage bounded and lets the UI stay responsive.
/// </summary>
public partial class OcrScanViewModel : ObservableObject
{
    private readonly IOcrService _ocr;
    private readonly Action<string, OcrResult> _routeToForm;

    private readonly Channel<OcrQueueItem> _processingChannel;
    private readonly CancellationTokenSource _cts = new();
    private Task? _workerTask;

    public OcrScanViewModel(IOcrService ocr, Action<string, OcrResult> routeToForm)
    {
        _ocr = ocr;
        _routeToForm = routeToForm;
        // Bounded channel: at most 4 items in flight. The producer enqueues
        // everything, the consumer pulls one at a time. A drop of 20 slips
        // means the user can start reviewing row 1 while row 5 is still
        // being processed.
        _processingChannel = Channel.CreateBounded<OcrQueueItem>(new BoundedChannelOptions(64)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
        _workerTask = Task.Run(ProcessQueueAsync);
        Mode = OcrMode.General;
    }

    // ---- Mode picker (applies to all queued items) ----
    [ObservableProperty] private OcrMode _mode = OcrMode.General;

    partial void OnModeChanged(OcrMode value)
    {
        StatusMessage = value switch
        {
            OcrMode.General  => "General: AI will classify each slip (sale vs purchase) before extracting.",
            OcrMode.Sale     => "Sale: AI will extract customer + items for each slip.",
            OcrMode.Purchase => "Purchase: AI will extract supplier + items for each slip.",
            _                => ""
        };
    }

    // ---- Queue ----
    public ObservableCollection<OcrQueueItem> Queue { get; } = new();

    private OcrQueueItem? _selected;
    public OcrQueueItem? Selected
    {
        get => _selected;
        // Phase AX+: notify ALL the visibility-computed properties so the review
        // surface / empty state / file-header bindings stay in sync.
        set
        {
            if (_selected == value) return;
            _selected = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(IsReviewVisible));
            OnPropertyChanged(nameof(IsEmptyStateVisible));
        }
    }

    public bool HasSelection => _selected != null;

    /// <summary>Visibility for the right-pane review surface. Phase AX+:
    /// returns the resolved Visibility directly so the XAML binding can
    /// avoid nested-MarkupExtension parsing of {Binding ... Converter=...}
    /// inside a child Grid that changes DataContext to the Selected item.</summary>
    public Visibility IsReviewVisible => _selected != null ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Visibility for the empty-state drop zone. Inverse of IsReviewVisible.</summary>
    public Visibility IsEmptyStateVisible => _selected != null ? Visibility.Collapsed : Visibility.Visible;

    [ObservableProperty] private string _statusMessage = "Drop or attach a pile of invoice images to start the batch.";
    [ObservableProperty] private bool _isBusy;

    /// <summary>"Processing image 3 of 12" — drives the top progress strip.</summary>
    [ObservableProperty] private string _batchProgress = "";
    [ObservableProperty] private double _batchProgressValue;
    [ObservableProperty] private double _batchProgressMax = 1;

    // ---- Counts (driven by Queue collection changes) ----
    public int TotalCount => Queue.Count;
    public int DoneCount => Queue.Count(q => q.Status == OcrQueueStatus.Done);
    public int ApprovedCount => Queue.Count(q => q.Status == OcrQueueStatus.Approved);
    public int SkippedCount => Queue.Count(q => q.Status == OcrQueueStatus.Skipped);
    public int FailedCount => Queue.Count(q => q.Status == OcrQueueStatus.Failed);
    public int ProcessingCount => Queue.Count(q => q.Status == OcrQueueStatus.Processing);

    public OcrScanViewModel() : this(null!, null!) { /* design-time only */ }

    // =========================================================================================
    // IMAGE ATTACHMENT — single + multi + drag/drop
    // =========================================================================================

    /// <summary>Single-image attach — opens a file picker. Kept for the button on the top bar.</summary>
    [RelayCommand]
    public void AttachImage()
    {
        try
        {
            var dlg = new OpenFileDialog
            {
                Filter = "Invoice Images|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff;*.pdf|All files|*.*",
                Title = "Select one or more invoice images",
                Multiselect = true   // Phase AW+: enable multi-select in the dialog
            };
            if (dlg.ShowDialog() != true) return;
            EnqueueImages(dlg.FileNames);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Attach failed: {ex.Message}";
            Serilog.Log.Error(ex, "[OCR-Queue] AttachImage threw");
        }
    }

    /// <summary>Drop handler — called from the view's Drop event. Accepts a list of file paths.</summary>
    public void EnqueueImages(IEnumerable<string> paths)
    {
        if (paths == null) return;
        var added = 0;
        foreach (var p in paths)
        {
            if (string.IsNullOrWhiteSpace(p)) continue;
            if (!File.Exists(p)) continue;
            // Skip duplicates
            if (Queue.Any(q => string.Equals(q.ImagePath, p, StringComparison.OrdinalIgnoreCase))) continue;
            // Only accept known image/PDF extensions
            var ext = Path.GetExtension(p).ToLowerInvariant();
            if (ext is not ".jpg" and not ".jpeg" and not ".png" and not ".bmp" and not ".tif" and not ".tiff" and not ".pdf")
                continue;

            var item = new OcrQueueItem(p) { Index = Queue.Count + 1, Mode = Mode };
            Queue.Add(item);
            _processingChannel.Writer.TryWrite(item);
            added++;
        }
        if (added > 0)
        {
            RefreshCounts();
            UpdateBatchProgress();
            // Auto-select the first newly-added item so the user sees something
            if (Selected == null) Selected = Queue.FirstOrDefault();
            StatusMessage = $"📎 Added {added} image(s) to the queue. OCR runs in the background — start reviewing the first row now.";
            Serilog.Log.Information("[OCR-Queue] Enqueued {Count} images; total={Total}", added, Queue.Count);
        }
    }

    // =========================================================================================
    // BACKGROUND WORKER — one OCR job at a time
    // =========================================================================================

    private async Task ProcessQueueAsync()
    {
        try
        {
            await foreach (var item in _processingChannel.Reader.ReadAllAsync(_cts.Token))
            {
                // Phase AW+ thread fix: this whole loop runs on the thread pool
                // (Task.Run in the ctor). WPF will crash if a CollectionView sees
                // changes to its SourceCollection from a non-Dispatcher thread.
                // So: ONLY mutate Queue / item properties from the UI thread.
                // The actual OCR work (await _ocr.SmartParseAsync) is naturally
                // async — the PaddleOCR/Groq HTTP happens off the UI thread but
                // doesn't touch any bound collection. The result is then handed
                // back to the UI thread for adoption.
                if (_ocr == null)
                {
                    await SetItemFailedAsync(item, "OCR service not available.");
                    continue;
                }

                // Mark Processing on the UI thread — raises PropertyChanged safely.
                await RunOnUiAsync(() =>
                {
                    item.Status = OcrQueueStatus.Processing;
                    item.ErrorMessage = null;
                    RefreshCounts();
                    UpdateBatchProgress();
                });

                // Heavy work stays on the worker thread.
                OcrResult? result = null;
                string? errMsg = null;
                try
                {
                    result = await _ocr.SmartParseAsync(item.ImagePath, Mode);
                }
                catch (Exception ex)
                {
                    errMsg = ex.Message;
                    Serilog.Log.Error(ex, "[OCR-Queue] Exception on {Path}", item.ImagePath);
                }

                // Hand the result back to the UI thread for the bound mutations.
                await RunOnUiAsync(() =>
                {
                    if (result == null)
                    {
                        item.Status = OcrQueueStatus.Failed;
                        item.ErrorMessage = errMsg ?? "Unknown error.";
                    }
                    else if (!result.Success)
                    {
                        item.Status = OcrQueueStatus.Failed;
                        item.ErrorMessage = result.ErrorMessage ?? "Unknown OCR error.";
                        Serilog.Log.Warning("[OCR-Queue] Failed {Path}: {Err}", item.ImagePath, item.ErrorMessage);
                    }
                    else
                    {
                        item.AdoptResult(result);
                        Serilog.Log.Information("[OCR-Queue] OK {Path} — {Lines} lines, total={Total}",
                            item.ImagePath, result.LineItems?.Count ?? 0, result.GrandTotal);
                    }
                    RefreshCounts();
                    UpdateBatchProgress();
                });
            }
        }
        catch (OperationCanceledException) { /* shutdown */ }
    }

    /// <summary>Phase AW+ thread fix: marshals a unit of work to the UI thread.
    /// WPF ObservableCollection / PropertyChanged events must originate on the
    /// Dispatcher thread, or the bound ListBox/TextBox/DataGrid will throw
    /// "CollectionView does not support changes to its SourceCollection from
    /// a thread different from the Dispatcher thread."</summary>
    private static Task RunOnUiAsync(Action action)
    {
        var d = Application.Current?.Dispatcher;
        if (d == null || d.CheckAccess()) { action(); return Task.CompletedTask; }
        return d.InvokeAsync(action).Task;
    }

    private Task SetItemFailedAsync(OcrQueueItem item, string err)
        => RunOnUiAsync(() =>
        {
            item.Status = OcrQueueStatus.Failed;
            item.ErrorMessage = err;
            RefreshCounts();
            UpdateBatchProgress();
        });

    // =========================================================================================
    // PER-ROW ACTIONS
    // =========================================================================================

    [RelayCommand]
    public void ApproveSelected()
    {
        if (Selected == null) return;
        // Push the user's edits into a fresh OcrResult before approving
        Selected.Result = BuildResultFromEditable(Selected);
        Selected.Status = OcrQueueStatus.Approved;
        Selected.IsApproved = true;
        RefreshCounts();
        MoveToNextPending();
    }

    [RelayCommand]
    public void SkipSelected()
    {
        if (Selected == null) return;
        Selected.Status = OcrQueueStatus.Skipped;
        RefreshCounts();
        MoveToNextPending();
    }

    [RelayCommand]
    public async Task RerunSelected()
    {
        if (Selected == null || _ocr == null) return;
        Selected.Status = OcrQueueStatus.Processing;
        Selected.ErrorMessage = null;
        RefreshCounts();
        UpdateBatchProgress();
        try
        {
            var result = await _ocr.SmartParseAsync(Selected.ImagePath, Mode);
            if (result.Success) Selected.AdoptResult(result);
            else
            {
                Selected.Status = OcrQueueStatus.Failed;
                Selected.ErrorMessage = result.ErrorMessage ?? "Unknown error.";
            }
        }
        catch (Exception ex)
        {
            Selected.Status = OcrQueueStatus.Failed;
            Selected.ErrorMessage = ex.Message;
        }
        RefreshCounts();
        UpdateBatchProgress();
    }

    [RelayCommand]
    public void RemoveSelected()
    {
        if (Selected == null) return;
        var idx = Queue.IndexOf(Selected);
        Queue.Remove(Selected);
        ReindexQueue();
        Selected = Queue.Count > 0 ? Queue[Math.Min(idx, Queue.Count - 1)] : null;
        RefreshCounts();
        UpdateBatchProgress();
    }

    [RelayCommand]
    public void ClearAll()
    {
        Queue.Clear();
        Selected = null;
        RefreshCounts();
        UpdateBatchProgress();
        StatusMessage = "Queue cleared.";
    }

    /// <summary>Phase AW+ vision-only re-try. Bypasses PaddleOCR and sends the
    /// image directly to Groq Vision. Use when the local OCR produced garbled
    /// text and the structured fields came back empty — vision reads pixels,
    /// so it often does much better on handwritten slips.</summary>
    [RelayCommand]
    public async Task RerunVision()
    {
        if (Selected == null || _ocr == null) return;
        await RunOnUiAsync(() =>
        {
            Selected.Status = OcrQueueStatus.Processing;
            Selected.ErrorMessage = null;
            Selected.Result = null;
            Selected.EditableLineItems.Clear();
            Selected.EditableSupplier = null;
            Selected.EditableCustomer = null;
            Selected.EditableBillNumber = null;
            Selected.EditableDate = null;
            Selected.EditableGrandTotal = null;
            Selected.EditableRawText = null;
            Selected.NotifyMissingChanged();
            RefreshCounts();
            UpdateBatchProgress();
            StatusMessage = "📷 Re-trying with Groq Vision (sends the image directly)...";
        });
        try
        {
            var result = await _ocr.SmartParseVisionAsync(Selected.ImagePath, Mode);
            await RunOnUiAsync(() =>
            {
                if (!result.Success)
                {
                    Selected.Status = OcrQueueStatus.Failed;
                    Selected.ErrorMessage = result.ErrorMessage ?? "Vision re-try failed.";
                }
                else
                {
                    Selected.AdoptResult(result);
                    StatusMessage = $"✅ Vision re-try extracted {result.LineItems?.Count ?? 0} line item(s), total Rs. {result.GrandTotal:N2}. Review below.";
                }
                RefreshCounts();
                UpdateBatchProgress();
            });
        }
        catch (Exception ex)
        {
            await RunOnUiAsync(() =>
            {
                Selected.Status = OcrQueueStatus.Failed;
                Selected.ErrorMessage = ex.Message;
                RefreshCounts();
                UpdateBatchProgress();
            });
        }
    }

    /// <summary>Phase AW+ manual entry escape hatch. Skip OCR entirely and
    /// open the destination form pre-loaded with whatever fields the user
    /// already filled in (typically nothing — they type it all in the form).
    /// Use this when OCR consistently fails for a particular type of slip
    /// (e.g. very messy handwriting).</summary>
    [RelayCommand]
    public void OpenBlankForm()
    {
        if (Selected == null) { StatusMessage = "Select a slip first."; return; }
        var blank = _ocr?.CreateBlankResult(Mode) ?? new OcrResult
        {
            Success = true,
            DetectedMode = Mode == OcrMode.General ? OcrMode.Purchase : Mode,
            LineItems = new List<OcrLineItem>()
        };
        var (viewTag, viewName) = ResolveRoute(blank.DetectedMode ?? Mode);
        _routeToForm(viewTag, blank);
        StatusMessage = $"📝 Opened blank {viewName} — type the slip's details by hand.";
    }

    /// <summary>Process all approved items in one go — route each to its form.</summary>
    [RelayCommand]
    public void ProcessAllApproved()
    {
        var approved = Queue.Where(q => q.Status == OcrQueueStatus.Approved).ToList();
        if (approved.Count == 0)
        {
            StatusMessage = "Nothing to process — approve at least one row first.";
            return;
        }
        int routed = 0;
        foreach (var row in approved)
        {
            try
            {
                // Build a final result from the user's edits
                var finalResult = BuildResultFromEditable(row);
                var dest = finalResult.DetectedMode ?? Mode;
                var (viewTag, _) = ResolveRoute(dest);
                _routeToForm(viewTag, finalResult);
                row.Status = OcrQueueStatus.Skipped;   // mark as done in queue
                routed++;
            }
            catch (Exception ex)
            {
                row.ErrorMessage = $"Route failed: {ex.Message}";
            }
        }
        RefreshCounts();
        StatusMessage = $"✅ Routed {routed} approved item(s) to the destination form(s). Review and Save there.";
    }

    [RelayCommand]
    public void OpenSelectedInForm()
    {
        if (Selected == null) return;
        if (Selected.Status != OcrQueueStatus.Done && Selected.Status != OcrQueueStatus.Approved)
        {
            StatusMessage = "Wait for OCR to finish before opening in the form.";
            return;
        }
        var result = BuildResultFromEditable(Selected);
        var dest = result.DetectedMode ?? Mode;
        var (viewTag, viewName) = ResolveRoute(dest);
        _routeToForm(viewTag, result);
        StatusMessage = $"📂 Opened {viewName} with this slip's data.";
    }

    // =========================================================================================
    // HELPERS
    // =========================================================================================

    /// <summary>Phase AW+ mode→route mapping. Khata and Stock route to their
    /// dedicated views; Sale uses the New Sale flow; Purchase now uses the
    /// v20 QuickReceiveStock modal (NOT the legacy NewPurchaseView, which
    /// doesn't have the v20 auto-fill / auto-create-category fixes). Returns
    /// the view tag (for MainWindow navigation) and a human-readable name
    /// (for status messages).</summary>
    private static (string viewTag, string viewName) ResolveRoute(OcrMode mode) => mode switch
    {
        OcrMode.Sale     => ("newsale",     "New Sale"),
        // Phase BI Plus v20 (OcrRouteFix): route Purchase OCR to the v20 path
        // (QuickReceiveStock modal) so saves get the auto-fill / auto-create-
        // category safety nets. Previously the legacy NewPurchaseView was
        // getting the OCR data, and its save would silently fail.
        OcrMode.Purchase => ("purchase",    "Receive Stock"),
        OcrMode.Khata    => ("khata",       "Record Payment"),
        OcrMode.Stock    => ("quickstock",  "Quick Stock"),
        // General mode defaults to purchase (existing behaviour)
        _                => ("purchase",    "Receive Stock")
    };

    private OcrResult BuildResultFromEditable(OcrQueueItem item)
    {
        // Start from the OCR result, then overlay the user's edits. The
        // destination form expects an OcrResult, not the editable model.
        // Phase AX+: route fields per mode. A Khata slip should NOT carry
        // SupplierName/GrandTotal/LineItems; a Stock slip should NOT carry
        // SupplierName/BillNumber/GrandTotal.
        var src = item.Result ?? new OcrResult { Success = true, DetectedMode = item.Mode };
        var result = new OcrResult
        {
            Success = true,
            DetectedMode = src.DetectedMode,
            Confidence = src.Confidence,
            BillDate = item.EditableDate ?? src.BillDate,
            Notes = src.Notes,
            ErrorMessage = null
        };
        switch (item.Mode)
        {
            case OcrMode.Khata:
                result.KhataPartyName = item.EditableKhataPartyName ?? src.KhataPartyName;
                result.KhataPartyType = item.EditableKhataPartyType ?? src.KhataPartyType;
                result.KhataAmount = item.EditableKhataAmount ?? src.KhataAmount;
                result.KhataReference = item.EditableKhataReference ?? src.KhataReference;
                break;
            case OcrMode.Stock:
                result.Notes = item.EditableStockNote ?? src.Notes ?? src.KhataReference;
                result.LineItems = item.EditableLineItems.Select(li => new OcrLineItem
                {
                    Name = li.Name, Quantity = li.Quantity, Unit = li.Unit, Rate = 0m, Total = 0m
                }).ToList();
                break;
            default:
                // Sale / Purchase / General — full set
                result.SupplierName = item.EditableSupplier ?? src.SupplierName;
                result.CustomerName = item.EditableCustomer ?? src.CustomerName;
                result.BillNumber = item.EditableBillNumber ?? src.BillNumber;
                result.GrandTotal = item.EditableGrandTotal ?? src.GrandTotal;
                result.RawText = src.RawText;
                result.LineItems = item.EditableLineItems.Select(li => new OcrLineItem
                {
                    Name = li.Name,
                    Quantity = li.Quantity,
                    Unit = li.Unit,
                    Rate = li.Rate,
                    Total = li.Total
                }).ToList();
                break;
        }
        return result;
    }

    private void MoveToNextPending()
    {
        // Jump to the next un-approved, un-skipped row
        var next = Queue.FirstOrDefault(q =>
            q.Status != OcrQueueStatus.Approved &&
            q.Status != OcrQueueStatus.Skipped);
        if (next != null) Selected = next;
        UpdateBatchProgress();
    }

    private void ReindexQueue()
    {
        for (int i = 0; i < Queue.Count; i++) Queue[i].Index = i + 1;
    }

    private void RefreshCounts()
    {
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(DoneCount));
        OnPropertyChanged(nameof(ApprovedCount));
        OnPropertyChanged(nameof(SkippedCount));
        OnPropertyChanged(nameof(FailedCount));
        OnPropertyChanged(nameof(ProcessingCount));
    }

    private void UpdateBatchProgress()
    {
        var total = Queue.Count;
        var done = Queue.Count(q => q.Status is OcrQueueStatus.Done or OcrQueueStatus.Approved or OcrQueueStatus.Skipped or OcrQueueStatus.Failed);
        BatchProgressMax = Math.Max(1, total);
        BatchProgressValue = done;
        if (total == 0) BatchProgress = "";
        else if (done < total) BatchProgress = $"Processing image {done + 1} of {total}…";
        else BatchProgress = $"Done — {total} image(s) processed.";
    }

    /// <summary>Cleanly stop the background worker (called from MainWindow on app close).</summary>
    public void Shutdown()
    {
        _processingChannel.Writer.TryComplete();
        _cts.Cancel();
    }
}
