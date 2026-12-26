using System;
using System.Collections.Generic;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using Microsoft.Extensions.Logging;

namespace ALBARQ.Services;

/// <summary>
/// FBR invoice service — when enabled, the sale/PDF format includes:
///   - NTN/STRN fields
///   - Tax computation (default 18% sales tax, configurable)
///   - Sequential invoice numbering with FBR prefix
///   - QR-code-ready data block (QR generation is v1.1; structure is here)
/// </summary>
public interface IFbrService
{
    bool IsFbrMode { get; }
    void SetFbrMode(bool enabled);
    FbrInvoiceFormat GetInvoiceFormat();
    string FormatInvoiceNumber(long sequence);
}

public class FbrInvoiceFormat
{
    public bool IncludeNTN { get; set; }
    public string InvoicePrefix { get; set; } = "S-";
    public decimal TaxRate { get; set; } = 0;
    public bool IncludeQR { get; set; } = false;
    public string FormatName => IncludeNTN ? "FBR-Compliant" : "Standard";

    /// <summary>Mandatory FBR fields shown in invoice header when FBR mode is on.</summary>
    public List<string> RequiredHeaderFields => new()
    {
        "Seller NTN",
        "Seller STRN",
        "Buyer NTN",
        "Buyer Name",
        "Invoice Date",
        "Sequential Invoice #"
    };
}

public class FbrService : IFbrService
{
    private readonly ILogger<FbrService> _log;
    private readonly ISettingsRepository _settings;

    public FbrService(ILogger<FbrService> log, ISettingsRepository settings)
    {
        _log = log;
        _settings = settings;
        IsFbrMode = (settings.Get("fbr_mode") ?? "0") == "1";
    }

    public bool IsFbrMode { get; private set; }

    public void SetFbrMode(bool enabled)
    {
        IsFbrMode = enabled;
        _settings.Set("fbr_mode", enabled ? "1" : "0");
        _log.LogInformation("FBR mode set to {Mode}", enabled);
    }

    public FbrInvoiceFormat GetInvoiceFormat()
    {
        var taxRateStr = _settings.Get("default_tax_rate") ?? "0";
        decimal.TryParse(taxRateStr, out var taxRate);

        return new FbrInvoiceFormat
        {
            IncludeNTN = IsFbrMode,
            InvoicePrefix = IsFbrMode ? "FBR-" : "S-",
            TaxRate = IsFbrMode ? taxRate : 0,
            IncludeQR = IsFbrMode  // ready for v1.1 QR generation
        };
    }

    public string FormatInvoiceNumber(long sequence)
    {
        var fmt = GetInvoiceFormat();
        return $"{fmt.InvoicePrefix}{sequence:D6}";
    }
}
