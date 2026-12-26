using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using Microsoft.Extensions.Logging;

namespace ALBARQ.Services;

/// <summary>
/// AI service — Groq API integration for natural-language Q&A over business data.
/// Uses llama-3.3-70b-versatile by default (fast, accurate, free tier).
/// API key is read from app settings; never logged.
/// </summary>
public interface IAiService
{
    bool IsEnabled { get; }
    void Enable();
    void Disable();
    Task<AiResponse> AskAsync(string question, string? language = "en");
    /// <summary>FR-AI-006: deterministic local expense auto-categorization (no API call).</summary>
    ExpenseCategorySuggestion CategorizeExpense(string description);
    /// <summary>FR-AI-005: deterministic local NL search (no API call). Falls back to a SQL
    /// "search everywhere" query on the most relevant table based on detected keywords.</summary>
    LocalSearchResult LocalSearch(string query, DateTime? from = null, DateTime? to = null);
}

public class ExpenseCategorySuggestion
{
    public int CategoryId { get; set; }
    public string CategoryName { get; set; } = "";
    public decimal Confidence { get; set; }   // 0..1
    public string Rationale { get; set; } = "";
}

public class LocalSearchResult
{
    public string Kind { get; set; } = "";        // "sales" | "purchases" | "expenses" | "items" | "customers"
    public string Sql { get; set; } = "";          // the SQL we ran
    public int RowCount { get; set; }
    public string Summary { get; set; } = "";
    public List<Dictionary<string, object?>> Rows { get; set; } = new();
}

public class AiResponse
{
    public bool Success { get; set; }
    public string Answer { get; set; } = string.Empty;
    public string? ErrorMessage { get; set; }
    public string? GeneratedSql { get; set; }
    public int TokensUsed { get; set; }
    public List<AiChartData> Charts { get; set; } = new();
}

public class AiChartData
{
    public string Type { get; set; } = "bar";
    public string Title { get; set; } = string.Empty;
    public Dictionary<string, decimal> Series { get; set; } = new();
}

/// <summary>
/// Real Groq AI service.
/// FR-AI-008: opt-in per session.
/// FR-AI-009: read-only — no INSERT/UPDATE/DELETE in generated SQL.
/// FR-AI-011: rate-limited via simple token bucket.
/// </summary>
public class GroqAiService : IAiService
{
    private readonly ILogger<GroqAiService> _log;
    private readonly ISettingsRepository _settings;
    private readonly HttpClient _http;
    private const string Endpoint = "https://api.groq.com/openai/v1/chat/completions";
    private const string Model = "llama-3.3-70b-versatile";
    private DateTime _lastCall = DateTime.MinValue;
    private const int MinIntervalMs = 1500;  // simple rate limit: 1 call per 1.5s

    public bool IsEnabled { get; private set; }

    public GroqAiService(ILogger<GroqAiService> log, ISettingsRepository settings)
    {
        _log = log;
        _settings = settings;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        IsEnabled = (_settings.Get("ai_enabled") ?? "0") == "1";
    }

    public void Enable()
    {
        IsEnabled = true;
        _settings.Set("ai_enabled", "1");
        _log.LogInformation("AI enabled");
    }

    public void Disable()
    {
        IsEnabled = false;
        _settings.Set("ai_enabled", "0");
        _log.LogInformation("AI disabled");
    }

    /// <summary>FR-AI-006: this implementation defers to the LocalAiService for deterministic
    /// local categorization. (The DI container resolves the LocalAiService for this call.)</summary>
    public ExpenseCategorySuggestion CategorizeExpense(string description) =>
        new ExpenseCategorySuggestion { CategoryId = 7, CategoryName = "Other", Confidence = 0, Rationale = "Use LocalAiService for categorization" };

    /// <summary>FR-AI-005: this implementation defers to the LocalAiService for deterministic
    /// local search. (The DI container resolves the LocalAiService for this call.)</summary>
    public LocalSearchResult LocalSearch(string query, DateTime? from = null, DateTime? to = null) =>
        new LocalSearchResult { Summary = "Use LocalAiService for local search" };

    public async Task<AiResponse> AskAsync(string question, string? language = "en")
    {
        if (!IsEnabled)
        {
            return new AiResponse
            {
                Success = false,
                ErrorMessage = "AI is disabled. Enable in Settings → AI Configuration."
            };
        }

        var apiKey = _settings.Get("groq_api_key");
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new AiResponse
            {
                Success = false,
                ErrorMessage = "No Groq API key configured. Add it in Settings → AI Configuration."
            };
        }

        // FR-AI-011: rate limit
        var sinceLast = (DateTime.UtcNow - _lastCall).TotalMilliseconds;
        if (sinceLast < MinIntervalMs)
        {
            await Task.Delay(MinIntervalMs - (int)sinceLast);
        }
        _lastCall = DateTime.UtcNow;

        try
        {
            var sysPrompt = language == "ur"
                ? "You are AL-BARQ AI assistant. Reply in Roman Urdu. Help the user with their ceramics/sanitary shop business. Be brief and clear."
                : "You are AL-BARQ AI assistant. Help the user with their ceramics/sanitary shop business. Be brief and clear. " +
                  "If asked about data (sales, stock, khata), summarize in plain text — the app handles charts.";

            var req = new GroqRequest
            {
                Model = Model,
                Messages = new List<GroqMessage>
                {
                    new() { Role = "system", Content = sysPrompt },
                    new() { Role = "user", Content = question }
                },
                MaxTokens = 1024,
                Temperature = 0.3
            };

            using var httpReq = new HttpRequestMessage(HttpMethod.Post, Endpoint);
            httpReq.Headers.Add("Authorization", $"Bearer {apiKey}");
            httpReq.Content = JsonContent.Create(req);

            using var resp = await _http.SendAsync(httpReq);
            var body = await resp.Content.ReadAsStringAsync();

            if (!resp.IsSuccessStatusCode)
            {
                _log.LogWarning("Groq API {Status}: {Body}", resp.StatusCode, body.Substring(0, Math.Min(300, body.Length)));
                // Phase BI Plus v7: parse the response body for a useful message.
                // 401 = bad/expired key; 429 = rate limited; 5xx = Groq outage.
                string msg = resp.StatusCode switch
                {
                    System.Net.HttpStatusCode.Unauthorized => "Groq API key is invalid or expired. Check Settings → AI Configuration.",
                    System.Net.HttpStatusCode.Forbidden => "Groq rejected the request. Your account may be suspended or the key lacks permissions.",
                    System.Net.HttpStatusCode.TooManyRequests => "Groq rate limit hit. Wait a minute or upgrade your plan at console.groq.com.",
                    System.Net.HttpStatusCode.NotFound => "Groq model not found. The endpoint may have changed; check for an app update.",
                    _ when (int)resp.StatusCode >= 500 => $"Groq server error ({(int)resp.StatusCode}). Their service may be down — try again in a few minutes.",
                    _ => $"Groq API error {(int)resp.StatusCode}. Check your API key and internet connection."
                };
                return new AiResponse { Success = false, ErrorMessage = msg };
            }

            var groq = JsonSerializer.Deserialize<GroqResponse>(body);
            var answer = groq?.Choices?[0]?.Message?.Content?.Trim() ?? "(no response)";
            return new AiResponse
            {
                Success = true,
                Answer = answer,
                TokensUsed = groq?.Usage?.TotalTokens ?? 0
            };
        }
        catch (TaskCanceledException)
        {
            return new AiResponse { Success = false, ErrorMessage = "Groq API timeout (30s). Your internet may be slow or Groq may be overloaded. Try again." };
        }
        catch (HttpRequestException ex)
        {
            _log.LogWarning(ex, "Groq API network error");
            // Phase BI Plus v7: common causes on user PCs:
            //   - no internet on the user's PC
            //   - Windows Firewall blocking the app
            //   - DNS resolution failure
            //   - TLS handshake failure (older Win10 without TLS 1.2 enabled — see App.OnStartup)
            return new AiResponse
            {
                Success = false,
                ErrorMessage = $"Can't reach Groq API: {ex.Message}\n\n" +
                               "Common causes:\n" +
                               "  • No internet on this PC\n" +
                               "  • Windows Firewall blocking AL-BARQ\n" +
                               "  • Antivirus blocking HTTPS connections\n" +
                               "Try: switch AI Provider to 'Local only' (uses on-device Qwen, no internet needed)."
            };
        }
        catch (System.Security.Authentication.AuthenticationException ex)
        {
            _log.LogWarning(ex, "Groq API TLS error");
            return new AiResponse
            {
                Success = false,
                ErrorMessage = $"TLS/SSL handshake with Groq failed: {ex.Message}\n\n" +
                               "This is common on older Windows 10 builds. AL-BARQ now forces TLS 1.2/1.3 on startup — " +
                               "restart the app after updating. If still failing, switch to 'Local only' AI Provider."
            };
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Groq API unexpected error");
            return new AiResponse { Success = false, ErrorMessage = $"AI error: {ex.Message}" };
        }
    }
}

// Groq request/response DTOs
internal class GroqRequest
{
    [JsonPropertyName("model")] public string Model { get; set; } = "";
    [JsonPropertyName("messages")] public List<GroqMessage> Messages { get; set; } = new();
    [JsonPropertyName("max_tokens")] public int MaxTokens { get; set; }
    [JsonPropertyName("temperature")] public double Temperature { get; set; }
}

internal class GroqMessage
{
    [JsonPropertyName("role")] public string Role { get; set; } = "";
    [JsonPropertyName("content")] public string Content { get; set; } = "";
}

internal class GroqResponse
{
    [JsonPropertyName("choices")] public List<GroqChoice>? Choices { get; set; }
    [JsonPropertyName("usage")] public GroqUsage? Usage { get; set; }
}

internal class GroqChoice
{
    [JsonPropertyName("message")] public GroqMessage? Message { get; set; }
}

internal class GroqUsage
{
    [JsonPropertyName("total_tokens")] public int TotalTokens { get; set; }
}
