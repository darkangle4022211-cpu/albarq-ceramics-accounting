using System;
using System.Windows;
using ALBARQ.Core.Enums;
using ALBARQ.Core.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ALBARQ.Desktop.Themes;

/// <summary>
/// Phase B2: swaps the active "theme" (sidebar + active-nav colors) based on
/// which business the user is managing. The two theme dictionaries
/// (CeramicsTheme.xaml, WaterTanksTheme.xaml) are both merged into
/// App.Resources at startup; we just need to ensure the active one
/// is ordered AFTER the inactive one so its key values win on lookup.
///
/// Why move them around in-place instead of re-loading?
///   WPF's {DynamicResource} lookup walks the merged dictionary list from
///   first to last. Putting the active theme LAST in the merge list means
///   its values override the inactive theme for any key both define.
///   The two themes define the SAME keys with DIFFERENT colors, so this
///   gives a clean swap with no flicker and no need to reload XAML.
/// </summary>
public static class ThemeManager
{
    private const string CeramicsSource   = "Themes/CeramicsTheme.xaml";
    private const string WaterTanksSource = "Themes/WaterTanksTheme.xaml";

    /// <summary>
    /// Apply the theme for the given business. Idempotent: calling twice
    /// with the same unit is a no-op.
    /// </summary>
    public static void Apply(BusinessUnit unit)
    {
        var app = Application.Current;
        if (app == null) return;

        var dicts = app.Resources.MergedDictionaries;
        var target = unit == BusinessUnit.WaterTanks ? WaterTanksSource : CeramicsSource;
        var other  = unit == BusinessUnit.WaterTanks ? CeramicsSource   : WaterTanksSource;

        // Find the index of the active + inactive theme in the merge list.
        int targetIdx = -1, otherIdx = -1;
        for (int i = 0; i < dicts.Count; i++)
        {
            var src = dicts[i].Source?.ToString();
            if (src == null) continue;
            // Source URIs look like "pack://application:,,,/Themes/CeramicsTheme.xaml" or
            // "/Themes/CeramicsTheme.xaml" — match the trailing filename.
            if (src.EndsWith("/CeramicsTheme.xaml",   StringComparison.OrdinalIgnoreCase)) otherIdx = i;
            if (src.EndsWith("/WaterTanksTheme.xaml", StringComparison.OrdinalIgnoreCase))
            {
                if (unit == BusinessUnit.WaterTanks) targetIdx = i;
                else                                  otherIdx  = i;
            }
        }

        if (targetIdx < 0)
        {
            LogOnce("ThemeManager.Apply: active theme dictionary not found in App.Resources. " +
                    "Did you forget to merge Themes/CeramicsTheme.xaml + Themes/WaterTanksTheme.xaml in App.xaml?");
            return;
        }

        // Re-order so the active theme is AFTER the inactive one — its keys
        // win on DynamicResource lookup. We do this by moving the active
        // dictionary to the end of the list.
        if (targetIdx != dicts.Count - 1)
        {
            var activeDict = dicts[targetIdx];
            dicts.RemoveAt(targetIdx);
            dicts.Add(activeDict);
        }

        LogOnce($"ThemeManager.Apply: {unit} theme active.");
    }

    private static void LogOnce(string message)
    {
        // Use ILogger via DI so the line ends up in albarq-YYYYMMDD.log
        // alongside everything else. Falls back to Debug if DI is not ready.
        try
        {
            var sp = App.Services;
            var log = sp?.GetService<ILoggerFactory>()?.CreateLogger("ThemeManager");
            log?.LogInformation(message);
        }
        catch
        {
            System.Diagnostics.Debug.WriteLine(message);
        }
    }
}
