using System;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;

namespace ALBARQ.Services;

/// <summary>
/// NFR-MNT-005: auto-update checker.
///
/// On startup (and on a manual "Check for Updates" button) the app compares the running
/// version against a remote manifest. The manifest is a tiny JSON file:
///
///   {
///     "latest_version": "1.0.1",
///     "release_notes": "Bug fixes",
///     "download_url": "https://example.com/albarq-1.0.1-setup.exe",
///     "minimum_required": "1.0.0"
///   }
///
/// Behavior:
///   - Reads URL from setting "update_manifest_url" (nullable — disabled if empty).
///   - If URL is empty OR the request fails (offline, DNS error), falls back to a
///     local file `<appdir>/version-manifest.json` so an admin can drop a manifest
///     on a shared drive or USB stick for offline distribution.
///   - If both fail, returns IsUpdateAvailable=false silently — never blocks startup.
/// </summary>
public interface IUpdateChecker
{
    Task<UpdateCheckResult> CheckAsync();
}

public class UpdateCheckResult
{
    public bool Checked { get; set; }                 // True if we successfully fetched a manifest
    public string CurrentVersion { get; set; } = "";
    public string LatestVersion { get; set; } = "";
    public bool IsUpdateAvailable { get; set; }
    public bool IsMandatory { get; set; }             // Latest < minimum_required means user must upgrade
    public string DownloadUrl { get; set; } = "";
    public string ReleaseNotes { get; set; } = "";
    public string? ErrorMessage { get; set; }
}

public class UpdateChecker : IUpdateChecker
{
    private readonly ALBARQ.Core.Interfaces.ISettingsRepository _settings;
    private readonly string _localManifestFallback;

    public UpdateChecker(ALBARQ.Core.Interfaces.ISettingsRepository settings, string? localManifestPath = null)
    {
        _settings = settings;
        _localManifestFallback = localManifestPath ?? Path.Combine(AppContext.BaseDirectory, "version-manifest.json");
    }

    public async Task<UpdateCheckResult> CheckAsync()
    {
        var current = GetCurrentVersion();
        var result = new UpdateCheckResult { CurrentVersion = current.ToString() };

        // 1. Try the configured URL
        var url = _settings.Get("update_manifest_url");
        if (!string.IsNullOrWhiteSpace(url))
        {
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
                var json = await http.GetStringAsync(url);
                ParseAndCompare(json, result, current);
                return result;
            }
            catch (Exception ex)
            {
                result.ErrorMessage = $"URL fetch failed: {ex.Message}. Falling back to local manifest.";
            }
        }

        // 2. Fall back to local file
        if (File.Exists(_localManifestFallback))
        {
            try
            {
                var json = File.ReadAllText(_localManifestFallback);
                ParseAndCompare(json, result, current);
                result.ErrorMessage ??= "Used local fallback manifest.";
                return result;
            }
            catch (Exception ex)
            {
                result.ErrorMessage = $"Local manifest read failed: {ex.Message}";
            }
        }

        // 3. Silent no-op
        result.Checked = false;
        return result;
    }

    private void ParseAndCompare(string json, UpdateCheckResult result, Version current)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var latestStr = root.TryGetProperty("latest_version", out var lv) ? lv.GetString() ?? "" : "";
        if (string.IsNullOrWhiteSpace(latestStr))
        {
            result.ErrorMessage = "Manifest missing 'latest_version'.";
            return;
        }
        if (!Version.TryParse(latestStr, out var latest))
        {
            result.ErrorMessage = $"Manifest has invalid version: {latestStr}";
            return;
        }

        result.Checked = true;
        result.LatestVersion = latestStr;
        result.IsUpdateAvailable = latest > current;
        result.DownloadUrl = root.TryGetProperty("download_url", out var du) ? du.GetString() ?? "" : "";
        result.ReleaseNotes = root.TryGetProperty("release_notes", out var rn) ? rn.GetString() ?? "" : "";

        if (root.TryGetProperty("minimum_required", out var mr) && Version.TryParse(mr.GetString(), out var minVer))
        {
            result.IsMandatory = current < minVer;
        }
    }

    public static Version GetCurrentVersion()
    {
        var asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        if (info != null && Version.TryParse(info.InformationalVersion.Split('+')[0].Split('-')[0], out var v))
            return v;
        return new Version(1, 0, 0, 0);
    }
}
