using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;
using ALBARQ.Services;

namespace ALBARQ.Desktop.ViewModels;

/// <summary>
/// Phase AW+ OCR redesign: one row in the snap→review queue. Each row holds a
/// single image + its extracted result. The shop owner attaches a pile of Urdu
/// slips; each becomes a row. They tap each row to review, edit, approve, or skip.
///
/// The class is a plain <see cref="INotifyPropertyChanged"/> rather than an
/// <see cref="ObservableObject"/> because the editable fields (SupplierName,
/// CustomerName, line items) need to notify the bound TextBox/Grid that the
/// user just typed — and we don't want the post-edit value to overwrite the
/// OCR-detected value before the user explicitly approves.
/// </summary>
public sealed class OcrQueueItem : INotifyPropertyChanged
{
    public string ImagePath { get; }
    public string FileName => Path.GetFileName(ImagePath);

    /// <summary>Bitmap loaded once at attach time. The UI binds the left pane to this.</summary>
    public BitmapImage? ImageBitmap { get; }

    /// <summary>Sequential index in the queue. 1-based, shown in the row badge.</summary>
    public int Index { get; set; }

    /// <summary>Phase AX+: which mode this slip was scanned under. Set at enqueue
    /// time. Drives the review surface layout and the missing-fields banner —
    /// the right pane shouldn't ask for "Bill #" or "Line items" when the user
    /// is recording a Khata payment.</summary>
    public ALBARQ.Services.OcrMode Mode { get; set; } = ALBARQ.Services.OcrMode.General;

    /// <summary>Phase AX+: XAML-friendly string version of Mode for DataTriggers.
    /// "Sale" / "Purchase" / "Khata" / "Stock" / "General".</summary>
    public string ModeName
    {
        get => Mode.ToString();
    }

    private OcrQueueStatus _status = OcrQueueStatus.Queued;
    public OcrQueueStatus Status
    {
        get => _status;
        set { if (_status != value) { _status = value; OnChanged(); OnChanged(nameof(StatusBadge)); OnChanged(nameof(StatusColor)); } }
    }

    public string StatusBadge => Status switch
    {
        OcrQueueStatus.Queued     => "⏳ Queued",
        OcrQueueStatus.Processing => "🔄 Processing…",
        OcrQueueStatus.Done       => "✅ Extracted",
        OcrQueueStatus.Failed     => "❌ Failed",
        OcrQueueStatus.Approved   => "👍 Approved",
        OcrQueueStatus.Skipped    => "⏭ Skipped",
        _                         => Status.ToString()
    };

    public string StatusColor => Status switch
    {
        OcrQueueStatus.Queued     => "#64748B",
        OcrQueueStatus.Processing => "#2563EB",
        OcrQueueStatus.Done       => "#059669",
        OcrQueueStatus.Failed     => "#DC2626",
        OcrQueueStatus.Approved   => "#7C3AED",
        OcrQueueStatus.Skipped    => "#94A3B8",
        _                         => "#000000"
    };

    /// <summary>The OCR result. Null until processing completes successfully.</summary>
    private OcrResult? _result;
    public OcrResult? Result
    {
        get => _result;
        set
        {
            if (_result != value)
            {
                _result = value;
                // Re-broadcast the editable sub-fields so the binding system
                // refreshes the right pane when a new result lands.
                OnChanged();
                OnChanged(nameof(EditableSupplier));
                OnChanged(nameof(EditableCustomer));
                OnChanged(nameof(EditableBillNumber));
                OnChanged(nameof(EditableDate));
                OnChanged(nameof(EditableGrandTotal));
                OnChanged(nameof(EditableLineItems));
                OnChanged(nameof(EditableRawText));
                NotifyMissingChanged();
            }
        }
    }

    // Editable mirrors — user can fix OCR mistakes inline. Default to the OCR
    // value when Result is set; subsequent edits stay in the user-edited field.
    private string? _editableSupplier;
    public string? EditableSupplier
    {
        get => _editableSupplier ?? _result?.SupplierName;
        set { _editableSupplier = value; OnChanged(); NotifyMissingChanged(); }
    }

    private string? _editableCustomer;
    public string? EditableCustomer
    {
        get => _editableCustomer ?? _result?.CustomerName;
        set { _editableCustomer = value; OnChanged(); NotifyMissingChanged(); }
    }

    private string? _editableBillNumber;
    public string? EditableBillNumber
    {
        get => _editableBillNumber ?? _result?.BillNumber;
        set { _editableBillNumber = value; OnChanged(); NotifyMissingChanged(); }
    }

    private DateTime? _editableDate;
    public DateTime? EditableDate
    {
        get => _editableDate ?? _result?.BillDate;
        set { _editableDate = value; OnChanged(); NotifyMissingChanged(); }
    }

    private decimal? _editableGrandTotal;
    public decimal? EditableGrandTotal
    {
        get => _editableGrandTotal ?? _result?.GrandTotal;
        set { _editableGrandTotal = value; OnChanged(); NotifyMissingChanged(); }
    }

    /// <summary>Live-editable list. Bound to the right-pane DataGrid.
    /// When the OCR result lands, we copy the read-only line items into this
    /// collection so the user can correct names/qtys inline.</summary>
    public ObservableCollection<EditableLineItem> EditableLineItems { get; } = new();

    private string? _editableRawText;
    public string? EditableRawText
    {
        get => _editableRawText ?? _result?.RawText;
        set { _editableRawText = value; OnChanged(); }
    }

    // === Phase AX+: Khata-mode editable mirrors ===
    // The Khata flow only needs: party name, amount, date, reference. We keep
    // these as separate mirrors so the Khata review pane can bind directly to
    // them without pulling in the irrelevant Sale/Purchase fields.
    private string? _editableKhataPartyName;
    public string? EditableKhataPartyName
    {
        get => _editableKhataPartyName ?? _result?.KhataPartyName;
        set { _editableKhataPartyName = value; OnChanged(); NotifyMissingChanged(); }
    }

    private string? _editableKhataPartyType;
    public string? EditableKhataPartyType
    {
        get => _editableKhataPartyType ?? _result?.KhataPartyType;
        set { _editableKhataPartyType = value; OnChanged(); }
    }

    private decimal? _editableKhataAmount;
    public decimal? EditableKhataAmount
    {
        get => _editableKhataAmount ?? _result?.KhataAmount;
        set { _editableKhataAmount = value; OnChanged(); NotifyMissingChanged(); }
    }

    private string? _editableKhataReference;
    public string? EditableKhataReference
    {
        get => _editableKhataReference ?? _result?.KhataReference;
        set { _editableKhataReference = value; OnChanged(); }
    }

    // === Phase AX+: Stock-mode editable mirrors ===
    // The Stock flow only needs: date, note, line items. The EditableDate and
    // EditableLineItems already exist (shared with Sale/Purchase). Stock also
    // needs a dedicated Note field — we re-use EditableRawText as the note
    // surface (or fall back to KhataReference which is the closest free-text).
    public string? EditableStockNote
    {
        get => !string.IsNullOrEmpty(_editableStockNote) ? _editableStockNote
             : !string.IsNullOrEmpty(_result?.Notes) ? _result.Notes
             : _result?.KhataReference;
        set { _editableStockNote = value; OnChanged(); NotifyMissingChanged(); }
    }
    private string? _editableStockNote;

    private string? _errorMessage;
    public string? ErrorMessage
    {
        get => _errorMessage;
        set { if (_errorMessage != value) { _errorMessage = value; OnChanged(); } }
    }

    /// <summary>Phase AW+ UX: comma-separated list of fields the OCR missed AND
    /// that the user hasn't filled in yet. Drives the "missing details" banner
    /// in the review pane. The shop owner can see at a glance what they still
    /// need to type. Re-computed when the user edits any field.
    ///
    /// Phase AX+: mode-aware. Khata only asks for party + amount; Stock only
    /// asks for items + date + note; Sale/Purchase ask for the full set.
    /// Without this, the Khata banner used to read "Supplier, Customer, Bill #,
    /// Total, Line items" — none of which apply to a payment receipt.</summary>
    public string MissingFieldsSummary
    {
        get
        {
            var missing = new List<string>();
            if (Mode == ALBARQ.Services.OcrMode.Khata)
            {
                if (string.IsNullOrWhiteSpace(EditableKhataPartyName)) missing.Add("Party name");
                if (!EditableKhataAmount.HasValue || EditableKhataAmount == 0) missing.Add("Amount");
                return string.Join(", ", missing);
            }
            if (Mode == ALBARQ.Services.OcrMode.Stock)
            {
                if (!EditableDate.HasValue) missing.Add("Date");
                var hasRealLine = false;
                foreach (var li in EditableLineItems)
                    if (!string.IsNullOrWhiteSpace(li.Name)) { hasRealLine = true; break; }
                if (!hasRealLine) missing.Add("Items");
                return string.Join(", ", missing);
            }
            // Sale / Purchase / General — full set
            if (string.IsNullOrWhiteSpace(EditableSupplier)) missing.Add("Supplier");
            if (string.IsNullOrWhiteSpace(EditableCustomer)) missing.Add("Customer");
            if (string.IsNullOrWhiteSpace(EditableBillNumber)) missing.Add("Bill #");
            if (!EditableDate.HasValue) missing.Add("Date");
            if (!EditableGrandTotal.HasValue || EditableGrandTotal == 0) missing.Add("Total");
            var hasRealLine2 = false;
            foreach (var li in EditableLineItems)
                if (!string.IsNullOrWhiteSpace(li.Name)) { hasRealLine2 = true; break; }
            if (!hasRealLine2) missing.Add("Line items");
            return string.Join(", ", missing);
        }
    }

    public bool HasMissingFields => !string.IsNullOrEmpty(MissingFieldsSummary);

    /// <summary>Called by the editable-mirror setters so the MissingFieldsSummary
    /// re-broadcasts when the user fills in a field.</summary>
    internal void NotifyMissingChanged()
    {
        OnChanged(nameof(MissingFieldsSummary));
        OnChanged(nameof(HasMissingFields));
    }

    /// <summary>User ticked "approve this row" — for batch processing.</summary>
    private bool _isApproved;
    public bool IsApproved
    {
        get => _isApproved;
        set { if (_isApproved != value) { _isApproved = value; OnChanged(); } }
    }

    public OcrQueueItem(string imagePath)
    {
        ImagePath = imagePath;
        EditableLineItems.CollectionChanged += (_, _) => NotifyMissingChanged();
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;   // don't hold a file lock
            bmp.DecodePixelWidth = 800;                  // downscale for preview perf
            bmp.UriSource = new Uri(imagePath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            ImageBitmap = bmp;
        }
        catch
        {
            // Some formats (multi-page TIFF, weird PDFs) won't decode. The row
            // still appears in the queue; OCR will surface a more useful error
            // message when it tries to read pixels.
            ImageBitmap = null;
        }
    }

    /// <summary>Called by the ViewModel after SmartParse completes successfully.
    /// Copies OCR values into the editable mirrors (preserving any user edits).
    /// Phase AX+: mode-aware — the fields we copy depend on which mode this
    /// slip was scanned under, so the right review pane shows only relevant
    /// fields.</summary>
    public void AdoptResult(OcrResult r)
    {
        Result = r;
        // Clear all editable mirrors first so we don't leak Sale/Purchase values
        // into a Khata view (and vice versa).
        EditableLineItems.Clear();
        if (Mode == ALBARQ.Services.OcrMode.Khata)
        {
            // Reset Sale/Purchase-specific mirrors so the review pane doesn't
            // show stale "Supplier", "Bill #", "Total" values.
            _editableSupplier = null;
            _editableCustomer = null;
            _editableBillNumber = null;
            _editableGrandTotal = null;
            // Khata mirrors are read via ?? from Result.Khata* in their getters.
            // No need to set them explicitly.
        }
        else if (Mode == ALBARQ.Services.OcrMode.Stock)
        {
            // Stock mirrors — populate the line items, clear Sale/Purchase noise.
            _editableSupplier = null;
            _editableCustomer = null;
            _editableBillNumber = null;
            _editableGrandTotal = null;
            if (r.LineItems != null)
            {
                foreach (var li in r.LineItems)
                    EditableLineItems.Add(new EditableLineItem(li));
            }
        }
        else
        {
            // Sale / Purchase / General — full set.
            if (r.LineItems != null)
            {
                foreach (var li in r.LineItems)
                    EditableLineItems.Add(new EditableLineItem(li));
            }
        }
        // Phase AW+ UX: if OCR returned no line items in a line-item-requiring
        // mode, leave one empty row so the user has somewhere to type.
        if (Mode != ALBARQ.Services.OcrMode.Khata && EditableLineItems.Count == 0)
        {
            EditableLineItems.Add(new EditableLineItem(new OcrLineItem { Name = "", Quantity = 0, Unit = "", Rate = 0 }));
        }
        Status = OcrQueueStatus.Done;
        ErrorMessage = null;
        // Re-broadcast everything we might have changed.
        OnChanged(nameof(EditableSupplier));
        OnChanged(nameof(EditableCustomer));
        OnChanged(nameof(EditableBillNumber));
        OnChanged(nameof(EditableDate));
        OnChanged(nameof(EditableGrandTotal));
        OnChanged(nameof(EditableLineItems));
        OnChanged(nameof(EditableKhataPartyName));
        OnChanged(nameof(EditableKhataAmount));
        OnChanged(nameof(EditableKhataPartyType));
        OnChanged(nameof(EditableKhataReference));
        OnChanged(nameof(EditableStockNote));
        NotifyMissingChanged();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? p = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
}

/// <summary>Per-item status badge. The view binds colour + label from this enum.</summary>
public enum OcrQueueStatus
{
    Queued,
    Processing,
    Done,
    Failed,
    Approved,
    Skipped
}

/// <summary>Editable wrapper around OcrLineItem so the user can correct OCR
/// mistakes in the review pane. Mirrors OcrLineItem 1:1.</summary>
public sealed class EditableLineItem : INotifyPropertyChanged
{
    public OcrLineItem Source { get; }

    private string _name;
    public string Name
    {
        get => _name;
        set { if (_name != value) { _name = value; OnChanged(); } }
    }

    private decimal _quantity;
    public decimal Quantity
    {
        get => _quantity;
        set { if (_quantity != value) { _quantity = value; OnChanged(); OnChanged(nameof(Total)); } }
    }

    private string _unit;
    public string Unit
    {
        get => _unit;
        set { if (_unit != value) { _unit = value; OnChanged(); } }
    }

    private decimal _rate;
    public decimal Rate
    {
        get => _rate;
        set { if (_rate != value) { _rate = value; OnChanged(); OnChanged(nameof(Total)); } }
    }

    public decimal Total => Math.Round(Quantity * Rate, 2);

    public EditableLineItem(OcrLineItem src)
    {
        Source = src;
        _name = src.Name ?? "";
        _quantity = src.Quantity;
        _unit = src.Unit ?? "";
        _rate = src.Rate;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? p = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
}
