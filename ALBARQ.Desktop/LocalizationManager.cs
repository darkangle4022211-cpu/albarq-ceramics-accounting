using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Windows;

namespace ALBARQ.Desktop;

/// <summary>
/// Localization manager — swaps resource dictionaries at runtime for EN ⇄ Roman Urdu toggle.
/// Loads translations from Resources/Strings.json. JSON works reliably in single-file publish
/// (WPF .resx pack URI resolution is buggy in PublishSingleFile mode).
/// </summary>
public static class LocalizationManager
{
    public const string English = "en";
    public const string RomanUrdu = "ur";

    private static string _currentLanguage = English;
    private static Dictionary<string, string> _strings = new();

    public static string CurrentLanguage => _currentLanguage;

    /// <summary>Path to the strings file. Resolved at runtime, works in dev and single-file publish.</summary>
    private static string StringsPath
    {
        get
        {
            // AppContext.BaseDirectory works for both normal publish and single-file.
            // The Resources/Strings.json is copied to the output directory by the .csproj.
            return Path.Combine(AppContext.BaseDirectory, "Resources", "Strings.json");
        }
    }

    public static void SetLanguage(string lang)
    {
        _currentLanguage = lang == RomanUrdu ? RomanUrdu : English;
        Thread.CurrentThread.CurrentUICulture = new CultureInfo(_currentLanguage);
        UpdateApplicationResources();
    }

    /// <summary>Load saved language from settings on startup.</summary>
    public static void Initialize()
    {
        try
        {
            var settings = App.Services?.GetService(typeof(ALBARQ.Core.Interfaces.ISettingsRepository)) as ALBARQ.Core.Interfaces.ISettingsRepository;
            if (settings != null)
            {
                var lang = settings.Get("language");
                if (!string.IsNullOrEmpty(lang)) _currentLanguage = lang;
            }
        }
        catch { /* settings may not be ready yet */ }
        UpdateApplicationResources();
    }

    public static void UpdateApplicationResources()
    {
        LoadStrings();

        // Build a ResourceDictionary in code with one entry per key.
        // WPF data binding to {StaticResource AppTitle} works against Application.Current.Resources.
        var rd = new ResourceDictionary();
        // Tag this dictionary so we can identify it later (instead of guessing via key presence).
        rd["__ALBARQ_StringsDict__"] = _currentLanguage;
        foreach (var kv in _strings)
        {
            rd[kv.Key] = kv.Value;
        }

        // Replace the strings dictionary in App.Resources
        var app = Application.Current;
        if (app == null) return;

        // Remove ONLY the previous strings dictionary (identified by our tag) — not any
        // other dictionary that happens to contain a key called "AppTitle". This is the
        // correct fix for the prior fragile pattern that could accidentally remove Styles.xaml.
        ResourceDictionary? previous = null;
        foreach (var d in app.Resources.MergedDictionaries)
        {
            if (d.Contains("__ALBARQ_StringsDict__")) { previous = d; break; }
        }
        if (previous != null) app.Resources.MergedDictionaries.Remove(previous);
        app.Resources.MergedDictionaries.Add(rd);
    }

    private static void LoadStrings()
    {
        try
        {
            var path = StringsPath;
            if (!File.Exists(path))
            {
                System.Diagnostics.Debug.WriteLine($"Strings.json not found at: {path}");
                _strings = new Dictionary<string, string>();
                return;
            }
            var json = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(json);
            _strings = new Dictionary<string, string>();
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.TryGetProperty(_currentLanguage, out var val))
                {
                    _strings[prop.Name] = val.GetString() ?? prop.Name;
                }
                else
                {
                    _strings[prop.Name] = prop.Name; // fallback to key
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to load strings: {ex.Message}");
            _strings = new Dictionary<string, string>();
        }
    }

    /// <summary>Convenience helper to get a localized string by key.</summary>
    public static string GetString(string key, string fallback = null)
    {
        if (Application.Current?.Resources != null)
        {
            if (Application.Current.Resources.Contains(key))
                return Application.Current.Resources[key] as string ?? fallback ?? key;
        }
        return fallback ?? key;
    }
}
