using System.Collections.Generic;
using ALBARQ.Core.Enums;

namespace ALBARQ.Core.Interfaces;

/// <summary>
/// Business context — the "which business am I in right now" service.
/// Phase B1: held a single BusinessUnit per launch (single-business-per-launch model).
/// Phase B3: now also exposes <see cref="CurrentBusinessId"/> as a SQL-friendly int so
/// repositories can hard-filter every read and stamp every write. This is what
/// makes Ceramics and WaterTanks two truly independent datasets inside one DB file.
///
/// Lives in ALBARQ.Core (not Services) so ALBARQ.Data repositories can depend on it
/// without creating a circular project reference.
/// </summary>
public interface IWaterTanksService
{
    BusinessUnit CurrentBusinessUnit { get; }

    /// <summary>
    /// Phase B3: int form of <see cref="CurrentBusinessUnit"/> for use as a SQL
    /// parameter. Repositories add <c>AND business_unit_id = @activeBusinessId</c>
    /// to every read, and stamp every write with this id, so the two businesses
    /// can never see or overwrite each other's rows.
    /// </summary>
    int CurrentBusinessId { get; }

    void SetActive(BusinessUnit unit);
    bool IsActive(BusinessUnit unit);
    IEnumerable<T> FilterByUnit<T>(IEnumerable<T> items, Func<T, int> unitSelector) where T : class;
    /// <summary>Display name of the active business ("Ceramics" or "Water Tanks").</summary>
    string ActiveBusinessName { get; }
    /// <summary>Display name in Roman Urdu.</summary>
    string ActiveBusinessNameRomanUrdu { get; }
}
