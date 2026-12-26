using System;
using System.Collections.Generic;
using System.Linq;
using ALBARQ.Core.Enums;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using Microsoft.Extensions.Logging;

namespace ALBARQ.Services;

/// <summary>
/// Business context service — holds the ACTIVE business the user is currently
/// managing. The launcher (BusinessSelectorView) sets this once at app start, or
/// again whenever the user clicks "Switch Business" in the main window header.
///
/// v1.0 (Phase B1): single-business-per-launch model. No toggle, no "Combined" view.
/// Data layer continues to use business_unit_id as the partition key.
///
/// v1.0 (Phase B3): every business-partitioned repository now reads
/// <see cref="IWaterTanksService.CurrentBusinessId"/> and uses it to add a
/// <c>WHERE business_unit_id = @bu</c> clause to every read, and stamps every
/// write with the same id. The interface itself lives in ALBARQ.Core.Interfaces
/// so the Data layer can depend on it without a circular project reference.
/// </summary>
public class WaterTanksService : IWaterTanksService
{
    private readonly ISettingsRepository _settings;
    private readonly ILogger<WaterTanksService> _log;

    public BusinessUnit CurrentBusinessUnit { get; private set; } = BusinessUnit.Ceramics;

    /// <summary>Phase B3: SQL-ready id for repository WHERE clauses.</summary>
    public int CurrentBusinessId => (int)CurrentBusinessUnit;

    public WaterTanksService(ISettingsRepository settings, ILogger<WaterTanksService> log)
    {
        _settings = settings;
        _log = log;
        // Restore the last-used business from settings (if any).
        var saved = settings.Get("active_business_unit");
        if (int.TryParse(saved, out var v) && Enum.IsDefined(typeof(BusinessUnit), v))
        {
            CurrentBusinessUnit = (BusinessUnit)v;
        }
    }

    public void SetActive(BusinessUnit unit)
    {
        CurrentBusinessUnit = unit;
        _settings.Set("active_business_unit", ((int)unit).ToString());
        _log.LogInformation("Active business set to: {Unit}", unit);
    }

    public bool IsActive(BusinessUnit unit) => CurrentBusinessUnit == unit;

    public IEnumerable<T> FilterByUnit<T>(IEnumerable<T> items, Func<T, int> unitSelector) where T : class
    {
        return items.Where(i => unitSelector(i) == (int)CurrentBusinessUnit);
    }

    public string ActiveBusinessName => CurrentBusinessUnit switch
    {
        BusinessUnit.Ceramics => "AL-BARQ Ceramics",
        BusinessUnit.WaterTanks => "AL-BARQ Water Tanks",
        _ => "AL-BARQ"
    };

    public string ActiveBusinessNameRomanUrdu => CurrentBusinessUnit switch
    {
        BusinessUnit.Ceramics => "البارق سرامکس",
        BusinessUnit.WaterTanks => "البارق واٹر ٹینکس",
        _ => "البارق"
    };
}
