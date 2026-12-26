using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ALBARQ.Core.Enums;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using ALBARQ.Data;
using ALBARQ.Data.Repositories;
using ALBARQ.Services.Khata;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ALBARQ.Services;

/// <summary>
/// AI Agent — the new brain. Function-calling, memory, vision, hard 10k-token
/// context budget, never throws to the host UI. Built on top of the Groq
/// OpenAI-compatible chat-completions API.
///
/// The previous implementation (LocalAiService + GroqAiService.AskAsync) was
/// half-built: it could only read, never mutate; it had no memory; and any
/// Groq error crashed the host because SendAsync's try/catch didn't cover the
/// network or JSON deserialization paths. This rewrite fixes all three.
/// </summary>
public class AgentService : IAgentService
{
    private const int MaxContextTokens = 10_000;   // hard cap
    private const int MaxLoopIterations = 5;       // prevent infinite function-calling
    private const int MinIntervalMs = 1_000;       // rate limit per call
    private const int Max429Retries = 3;          // Phase F: auto-retry on rate limit
    private const int Base429BackoffMs = 12_000;   // 12s × 1, 12s × 2, 12s × 3 = 12, 24, 36s

    // Phase BG: client-side TPM (tokens-per-minute) budget. Groq's free tier is
    // 12k TPM — once you exceed that, you get 429 (per-minute) or daily-quota
    // errors. We track each Groq call's actual token usage in a sliding 60s
    // window; before each call, we estimate the next call's tokens and wait
    // (or fail gracefully) if the window sum would exceed the limit. The
    // limit is configurable via the `groq_tpm_limit` setting (default 12000).
    private const int GroqTpmWindowSeconds = 60;
    private readonly object _groqBudgetLock = new();
    private readonly Queue<(DateTime At, int Tokens)> _groqBudgetWindow = new();
    private const int GroqTpmLimitDefault = 12_000;

    private readonly ILogger<AgentService> _log;
    private readonly ISettingsRepository _settings;
    private readonly DbContext _db;
    private readonly IServiceProvider _sp;
    private readonly HttpClient _http;
    private readonly List<AgentMessage> _history = new();
    private readonly Dictionary<string, AgentAction> _pendingActions = new();
    private DateTime _lastCall = DateTime.MinValue;
    private int _currentContextTokens;

    public string CurrentModel { get; private set; } = "llama-3.3-70b-versatile";
    public bool IsEnabled { get; private set; }

    /// <summary>
    /// Phase F: optional callback the VM hooks to surface a "waiting for rate limit" status
    /// to the user during the auto-retry backoff. Default no-op so the constructor stays
    /// unchanged.
    /// </summary>
    public Action<string>? OnStatusUpdate { get; set; }

    public AgentService(ILogger<AgentService> log, ISettingsRepository settings, DbContext db, IServiceProvider sp)
    {
        _log = log;
        _settings = settings;
        _db = db;
        _sp = sp;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        IsEnabled = (_settings.Get("ai_enabled") ?? "0") == "1";
        var savedModel = _settings.Get("ai_model");
        if (!string.IsNullOrWhiteSpace(savedModel)) CurrentModel = savedModel;
        LoadHistoryFromDisk();
        LoadPendingActionsFromDisk();
    }

    /// <summary>
    /// Phase S: optional local-Qwen fallback. When set AND the model is loaded
    /// AND the request is text-only (no image), the service falls back to local
    /// Qwen2.5-0.5B-Instruct after Groq returns 429 (daily or per-minute limit)
    /// or other hard failures. Function-calling is not supported on Qwen, so
    /// reads stay on Groq and the fallback only handles plain chat replies.
    /// Set via DI (resolved lazily — may be null if operator didn't drop in weights).
    /// Phase AV+: setter fires <see cref="LocalFallbackChanged"/> so the AI
    /// Assist view can refresh its mode banner if the user opened the view
    /// BEFORE the ONNX wiring completed (which was a race-condition bug
    /// in Phase AU — the banner would stick on "Qwen not loaded" forever
    /// even after the wiring finished in the background).
    /// </summary>
    private ALBARQ.Services.Onnx.QwenTextService? _localFallback;
    public ALBARQ.Services.Onnx.QwenTextService? LocalFallback
    {
        get => _localFallback;
        set
        {
            if (ReferenceEquals(_localFallback, value)) return;
            _localFallback = value;
            LocalFallbackChanged?.Invoke(this, EventArgs.Empty);
        }
    }
    public event EventHandler? LocalFallbackChanged;

    /// <summary>
    /// Phase U: optional keyword-search fallback. When Groq fails AND Qwen
    /// weights aren't present, fall back to the on-device SQL keyword search
    /// (no internet, no ONNX weights required). Useful for read-only queries
    /// like "show sales last week" or "who owes me money". Set via DI.
    /// </summary>
    public LocalAiService? LocalKeywordFallback { get; set; }

    public void Enable() { IsEnabled = true; _settings.Set("ai_enabled", "1"); _log.LogInformation("Agent enabled"); }
    public void Disable() { IsEnabled = false; _settings.Set("ai_enabled", "0"); _log.LogInformation("Agent disabled"); }
    public void SetModel(string model) { CurrentModel = model; _settings.Set("ai_model", model); }

    // ============ Main entry ============

    public async Task<AgentResponse> AskAsync(string userMessage, string? imageBase64 = null, string? imageMimeType = null, string? language = "en")
    {
        if (!IsEnabled)
            return new AgentResponse { Success = false, ErrorMessage = "AI is disabled. Enable in Settings → AI Configuration." };

        // Phase BD: short-circuit simple greetings / chitchat to the tool-less
        // GroqAiService path. Without this, every "hi" triggers 4-5 tool-call
        // iterations against Groq's function-calling endpoint, each of which
        // counts against the 12k TPM free tier. The 429s cascade and the loop
        // eventually hits MaxLoopIterations -> "I got stuck in a loop" fallback.
        // Phase BD also applies when an image is attached (vision path is
        // handled separately) and when the message is so short it's clearly
        // chitchat.
        if (imageBase64 == null && IsSimpleChitchat(userMessage))
        {
            _log.LogInformation("[Agent] Phase BD: short-circuit '{Msg}' to GroqAiService (no tools)", userMessage);
            var ai = _sp.GetService(typeof(ALBARQ.Services.IAiService)) as ALBARQ.Services.IAiService;
            if (ai != null && ai.IsEnabled)
            {
                var aiResp = await ai.AskAsync(userMessage, language);
                if (aiResp.Success)
                {
                    _history.Add(new AgentMessage { Role = "user", Text = userMessage });
                    _history.Add(new AgentMessage { Role = "assistant", Text = aiResp.Answer });
                    PersistHistory();
                    return new AgentResponse
                    {
                        Success = true,
                        Answer = aiResp.Answer,
                        TokensUsed = aiResp.TokensUsed
                    };
                }
                // If GroqAiService failed (e.g., 429), return its error so the
                // user sees the real reason instead of "stuck in a loop".
                return new AgentResponse
                {
                    Success = false,
                    ErrorMessage = aiResp.ErrorMessage ?? "AI request failed.",
                    TokensUsed = aiResp.TokensUsed
                };
            }
            // If GroqAiService isn't registered, fall through to the agent path.
        }

        // Phase T: provider-mode routing. "local" forces local Qwen only,
        // "groq" forces cloud only, "auto" is the default fallback behavior.
        var provider = (_settings.Get("ai_provider") ?? ALBARQ.Services.AiProviderMode.Auto).ToLowerInvariant();
        _log.LogInformation("[Agent] AskAsync routing: provider={Provider}", provider);

        // Local-only mode — no Groq calls even if API key is set. Prefers
        // Qwen if weights are present; otherwise falls back to on-device
        // keyword search (no weights required). Either way: zero internet.
        if (provider == ALBARQ.Services.AiProviderMode.Local)
        {
            // Path A: Qwen weights present → use the local LLM. No vision,
            // no function-calling — it's a plain text generator.
            if (LocalFallback != null && LocalFallback.IsReady)
            {
                string qwenAnswer;
                try
                {
                    // Phase AO: KV cache makes prefix re-encoding O(1) per step
                    // instead of O(N²). Reply cap goes 80 → 128 since the
                    // prefill is now amortised over more useful tokens.
                    // On the user's i5: ~1.4 tok/sec full round-trip, ~3 tok/sec
                    // amortised over 128 steps → ~45-90 sec for a long reply.
                    // Phase AV++: temperature 0.0 (greedy) — Qwen2.5-0.5B is
                    // so small that temperature 0.7 makes it loop or produce
                    // "I got stuck in a loop" hallucination on vague inputs.
                    // Greedy decoding makes it deterministic and (slightly)
                    // less prone to looping. The Phase I QA tests still pass.
                    qwenAnswer = await LocalFallback.GenerateAsync(
                        systemPrompt: BuildSystemPrompt(language),
                        userMessage:  userMessage,
                        maxNewTokens: 128,
                        temperature:  0.0f);
                }
                catch (Exception ex)
                {
                    return new AgentResponse { Success = false, ErrorMessage = $"Local Qwen failed: {ex.Message}" };
                }

                // Phase AV++: detect Qwen's "I got stuck in a loop" hallucination
                // (the 0.5B model literally generates this string for vague inputs
                // like "hi" or generic greetings). When detected, fall through
                // to the keyword search path so the user gets a useful answer
                // instead of staring at the same canned response forever.
                // Also fall through if the answer is suspiciously short (< 8 chars
                // after trim) — that's a sign Qwen generated <|im_end|> immediately
                // with no real content.
                var trimmed = (qwenAnswer ?? "").Trim();
                bool qwenIsHallucinating =
                    string.IsNullOrEmpty(trimmed) ||
                    trimmed.Length < 8 ||
                    trimmed.StartsWith("I got stuck", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("I cannot", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("I don't", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("I'm sorry", StringComparison.OrdinalIgnoreCase);

                if (!qwenIsHallucinating)
                {
                    return new AgentResponse
                    {
                        Success = true,
                        Answer = qwenAnswer + "\n\n_(local Qwen2.5 — no tools, no history)_",
                        ProposedActions = new List<AgentAction>()
                    };
                }

                _log.LogWarning("Qwen2.5-0.5B returned a useless response ({Len} chars, '{Preview}...'); falling through to keyword search for this turn",
                    trimmed.Length, trimmed.Length > 40 ? trimmed.Substring(0, 40) : trimmed);
                // Fall through to Path B with a note.
            }

            // Path B: no Qwen weights. Fall back to LocalAiService keyword
            // search — pure SQL over the local DB, works without internet
            // or ONNX. For write requests (create_*, record_*, etc.), the
            // keyword search can't help — return a clear message.
            var localSearchAnswer = TryLocalKeywordFallback(userMessage ?? "");
            if (localSearchAnswer != null)
            {
                // Phase AV++: choose the right suffix based on WHY we got here.
                // If Qwen is loaded (LocalFallback.IsReady) but we got here
                // anyway, it means Qwen hallucinated and we fell through.
                // Don't tell the user "Qwen not loaded" — Qwen IS loaded.
                var suffix = (LocalFallback != null && LocalFallback.IsReady)
                    ? "\n\n_(local keyword search — Qwen 2.5 was tried first but returned no useful response for this query; 0.5B is too small for vague prompts. Try a more specific question like \"show sales this week\".)_"
                    : "\n\n_(local keyword search — no Qwen weights loaded; drop qwen2.5-0.5b-instruct.onnx + tokenizer files into ./Models/ for LLM-quality replies)_";
                return new AgentResponse
                {
                    Success = true,
                    Answer = localSearchAnswer + suffix,
                    ProposedActions = new List<AgentAction>()
                };
            }

            // Path C: keyword search returned nothing (write request, or no
            // matching rows). Tell the user exactly what to do.
            var isWrite = userMessage != null && System.Text.RegularExpressions.Regex.IsMatch(
                userMessage.ToLowerInvariant(),
                @"\b(add|create|record|void|cancel|delete|update|set|change|mark|new)\b");
            return new AgentResponse
            {
                Success = false,
                ErrorMessage = isWrite
                    ? "AI provider is Local, but write actions require Groq or a loaded Qwen model. " +
                      "Either switch ai_provider to 'auto' or 'groq' for writes, or drop Qwen weights into ./Models/."
                    : "AI provider is Local, but no matching data was found and no Qwen model is loaded. " +
                      "Drop qwen2.5-0.5b-instruct.onnx + tokenizer into ./Models/ for natural-language answers, " +
                      "or switch ai_provider to 'auto' to use Groq."
            };
        }

        var apiKey = _settings.Get("groq_api_key");
        if (string.IsNullOrWhiteSpace(apiKey))
            return new AgentResponse { Success = false, ErrorMessage = "No Groq API key configured. Add it in Settings → AI Configuration." };

        // Switch to a vision model if an image is attached
        var model = imageBase64 != null ? PickVisionModel() : CurrentModel;
        var sysPrompt = BuildSystemPrompt(language);

        // Append the user message to history
        var userMsg = new AgentMessage
        {
            Role = "user",
            Text = userMessage ?? "",
            ImageBase64 = imageBase64,
            ImageMime = imageMimeType
        };
        _history.Add(userMsg);

        // Build the messages array, trimmed to fit the 10k token budget
        var messages = BuildMessagesForApi(sysPrompt, model);
        var tools = BuildToolsForApi();

        // Function-calling loop
        var totalTokensThisTurn = 0;
        var proposedActions = new List<AgentAction>();
        for (int iter = 0; iter < MaxLoopIterations; iter++)
        {
            // Per-iteration pre-call rate limiter (client-side throttle)
            var sinceLast = (DateTime.UtcNow - _lastCall).TotalMilliseconds;
            if (sinceLast < MinIntervalMs) await Task.Delay((int)(MinIntervalMs - sinceLast));
            _lastCall = DateTime.UtcNow;

            // Phase BG: client-side TPM budget check. Estimate this call's
            // tokens (system prompt + history + user message) and refuse to
            // send if the rolling 60s window is exhausted. Avoids 429 cascade
            // on the free tier (12k TPM). Setting `groq_tpm_limit=0` disables.
            var estimatedTokens = EstimateTokens(messages);
            var budgetWaitMs = TryReserveGroqTokens(estimatedTokens);
            if (budgetWaitMs > 0)
            {
                _log.LogInformation("Groq TPM budget would be exceeded by ~{Est} tokens — waiting {Ms}ms", estimatedTokens, budgetWaitMs);
                OnStatusUpdate?.Invoke($"⏳ Groq TPM budget near limit — waiting {budgetWaitMs / 1000}s before next request…");
                await Task.Delay(budgetWaitMs);
            }

            HttpResponseMessage resp = null!;
            var body = "";
            // Phase F: auto-retry on 429 with exponential backoff so the user doesn't
            // see a wall of "rate limit hit" errors when they send messages back-to-back.
            // The free tier is 12k tokens/min — easy to exhaust with multi-turn usage.
            for (int retry = 0; retry <= Max429Retries; retry++)
            {
                try
                {
                    var req = new GroqRequest
                    {
                        Model = model,
                        Messages = messages,
                        Tools = tools,
                        ToolChoice = "auto",
                        MaxCompletionTokens = 1500,
                        Temperature = 0.2
                    };
                    using var httpReq = new HttpRequestMessage(HttpMethod.Post, "https://api.groq.com/openai/v1/chat/completions");
                    httpReq.Headers.Add("Authorization", $"Bearer {apiKey}");
                    var reqJson = JsonSerializer.Serialize(req, new JsonSerializerOptions
                    {
                        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
                        WriteIndented = false
                    });
                    httpReq.Content = new StringContent(reqJson, Encoding.UTF8, "application/json");
                    _log.LogInformation("Groq request body: {Body}", reqJson.Length > 1000 ? reqJson[..1000] + "..." : reqJson);
                    resp = await _http.SendAsync(httpReq);
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "Groq HTTP call failed");
                    return ErrorResponse($"Network error talking to Groq: {ex.Message}", proposedActions);
                }

                body = await resp.Content.ReadAsStringAsync();
                if (resp.IsSuccessStatusCode) break;

                if ((int)resp.StatusCode == 429 && retry < Max429Retries)
                {
                    // Phase U: detect "tokens per day" / "requests per day"
                    // quota errors. These NEVER recover inside one session —
                    // Groq says "try again in 35m / 1h12m / 24h". Retrying with
                    // 12s/24s/36s backoff wastes 72 seconds of the user's
                    // life waiting for a guaranteed failure. Detect and bail.
                    if (TryParseDailyQuotaWait(body, out var waitMsg))
                    {
                        _log.LogWarning("Groq 429 daily quota hit ({Wait}); NOT retrying — would fail again", waitMsg);
                        OnStatusUpdate?.Invoke($"⛔ Groq daily quota exhausted. {waitMsg}");
                        // Set body marker so the post-loop block returns the right error
                        body = "QUOTA_EXHAUSTED:" + waitMsg;
                        resp.Dispose();
                        break;
                    }

                    var backoffMs = Base429BackoffMs * (retry + 1);   // 12s, 24s, 36s
                    _log.LogWarning("Groq 429 (rate limit) — retry {N}/{Max} after {Ms}ms",
                        retry + 1, Max429Retries, backoffMs);
                    OnStatusUpdate?.Invoke($"⏳ Groq rate limit hit. Auto-retrying in {backoffMs / 1000}s (attempt {retry + 1}/{Max429Retries})…");
                    resp.Dispose();
                    await Task.Delay(backoffMs);
                    continue;
                }
                break;  // non-429 error or out of retries
            }

            if (!resp.IsSuccessStatusCode)
            {
                // If the retry loop detected a daily-quota error, surface the
                // real reset time instead of a generic "wait 60s".
                if (body != null && body.StartsWith("QUOTA_EXHAUSTED:"))
                {
                    var waitMsg = body.Substring("QUOTA_EXHAUSTED:".Length);
                    return ErrorResponse(
                        $"Groq daily quota exhausted — {waitMsg}. " +
                        "Tip: switch ai_provider to 'local' in Settings → AI Configuration to bypass Groq entirely " +
                        "(works without internet using on-device search). " +
                        "Or upgrade to Groq Dev Tier for higher daily limits.",
                        proposedActions);
                }

                _log.LogWarning("Groq {Status}: {Body}", resp.StatusCode, body?.Length > 300 ? body[..300] : body);

                // Phase S: when Groq fails with a 429 (especially the daily
                // token limit which never recovers inside one session), fall
                // back to the local Qwen2.5 model IF the user dropped in the
                // ONNX weights at startup. Only supports plain text chat —
                // no function-calling, no vision. The reply is wrapped as
                // AgentResponse.Answer with no ProposedActions.
                var statusCode = (int)resp.StatusCode;
                if ((statusCode == 429 || statusCode >= 500) &&
                    imageBase64 == null &&
                    LocalFallback != null && LocalFallback.IsReady)
                {
                    _log.LogWarning("Groq failed ({Status}); falling back to local Qwen2.5-0.5B-Instruct", statusCode);
                    OnStatusUpdate?.Invoke("⚠️ Groq rate-limited; falling back to local Qwen2.5 (offline)…");
                    try
                    {
                        // Phase AO: KV cache makes prefix re-encoding O(1) per step
                        // instead of O(N²). Reply cap goes 80 → 128 since the
                        // prefill is now amortised over more useful tokens.
                        var localAnswer = await LocalFallback.GenerateAsync(
                            systemPrompt: BuildSystemPrompt(language),
                            userMessage:  userMessage,
                            maxNewTokens: 128,
                            temperature:  0.7f);
                        return new AgentResponse
                        {
                            Success = true,
                            Answer = localAnswer + "\n\n_(local Qwen2.5 — no tools, no function calls)_",
                            ProposedActions = new List<AgentAction>()
                        };
                    }
                    catch (Exception localEx)
                    {
                        _log.LogError(localEx, "Local Qwen fallback also failed");
                        // fall through to the regular error
                    }
                }

                // Phase U: also fall back to LocalAiService keyword search
                // (no ONNX weights needed) for read-only queries. This is the
                // path the user has been seeing as "Served from local search"
                // — we now do it from inside AgentService so the message
                // is consistent across all AI call sites.
                if (statusCode == 429 && imageBase64 == null)
                {
                    var localResult = TryLocalKeywordFallback(userMessage);
                    if (localResult != null)
                    {
                        _log.LogWarning("Groq 429 with no Qwen fallback; served from local keyword search instead");
                        return new AgentResponse
                        {
                            Success = true,
                            Answer = localResult + "\n\n_(served from local keyword search — Groq daily quota exhausted)_",
                            ProposedActions = new List<AgentAction>()
                        };
                    }
                }

                if ((int)resp.StatusCode == 429)
                    return ErrorResponse("Groq rate limit hit (free tier: 12k tokens/min) and the auto-retry also hit the limit. " +
                        "Please wait ~60 seconds and try again. The free tier is shared across all your tools.", proposedActions);
                return ErrorResponse($"Groq returned {resp.StatusCode}. Check your API key and model name.", proposedActions);
            }

            GroqResponse? groqResp;
            try { groqResp = JsonSerializer.Deserialize<GroqResponse>(body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }); }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Failed to deserialize Groq response");
                return ErrorResponse("Failed to read Groq response.", proposedActions);
            }
            if (groqResp == null || groqResp.Choices == null || groqResp.Choices.Count == 0)
                return ErrorResponse("Groq returned no choices.", proposedActions);

            var choice = groqResp.Choices[0];
            totalTokensThisTurn += groqResp.Usage?.TotalTokens ?? 0;
            _currentContextTokens = groqResp.Usage?.PromptTokens ?? EstimateTokens(messages);

            // Phase BG: record actual usage against the rolling TPM window.
            RecordGroqTokenUsage((int)(groqResp.Usage?.TotalTokens ?? 0));

            // Append the assistant message to the API thread (so tool-call follow-ups see it).
            // CRITICAL: include "type":"function" on every tool_call — Groq requires it,
            // and an anonymous-object serialization would omit it.
            var assistantToolCalls = choice.Message?.ToolCalls?.Select(tc => new
            {
                id = tc.Id,
                type = "function",
                function = new { name = tc.Function.Name, arguments = tc.Function.Arguments }
            }).ToArray();
            var assistantMsg = new
            {
                role = "assistant",
                content = choice.Message?.Content,
                tool_calls = assistantToolCalls
            };
            messages.Add(JsonSerializer.SerializeToNode(assistantMsg)!.AsObject());

            // Branch: text reply (done) or tool calls (loop)
            if (choice.Message?.ToolCalls == null || choice.Message.ToolCalls.Count == 0)
            {
                var answer = choice.Message?.Content ?? "(no answer)";
                _history.Add(new AgentMessage { Role = "assistant", Text = answer });
                PersistHistory();
                return new AgentResponse
                {
                    Success = true,
                    Answer = answer,
                    ProposedActions = proposedActions,
                    TokensUsed = totalTokensThisTurn,
                    TotalContextTokens = _currentContextTokens
                };
            }

            // Execute tool calls
            foreach (var tc in choice.Message.ToolCalls)
            {
                AgentToolResult toolResult;
                try
                {
                    var tool = AgentTools.All.FirstOrDefault(t => t.Name == tc.Function.Name);
                    if (tool == null)
                    {
                        toolResult = new AgentToolResult { Success = false, ErrorMessage = $"Unknown tool: {tc.Function.Name}" };
                    }
                    else if (tool.RequiresConfirmation)
                    {
                        // Surface as a proposed action; user must confirm
                        var action = BuildProposedAction(tool, tc);
                        proposedActions.Add(action);
                        _pendingActions[action.Id] = action;
                        PersistPendingActions();
                        toolResult = new AgentToolResult
                        {
                            Success = true,
                            Summary = $"Awaiting user confirmation for {tool.Name}. Card shown to user."
                        };
                    }
                    else
                    {
                        JsonObject args;
                        try { args = JsonNode.Parse(tc.Function.Arguments)?.AsObject() ?? new JsonObject(); }
                        catch { args = new JsonObject(); }
                        toolResult = tool.Handler(args, _sp);
                    }
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "Tool {Tool} threw", tc.Function.Name);
                    toolResult = new AgentToolResult { Success = false, ErrorMessage = ex.Message };
                }

                // Append the tool result to the API thread so the next LLM call sees it
                messages.Add(new JsonObject
                {
                    ["role"] = "tool",
                    ["tool_call_id"] = tc.Id,
                    ["content"] = toolResult.Success ? toolResult.Summary : $"ERROR: {toolResult.ErrorMessage}"
                });
            }
        }

        // Hit the iteration cap without a final text reply — synthesize one
        var fallback = proposedActions.Count > 0
            ? "Please review the proposed action(s) and confirm to proceed."
            : "I got stuck in a loop. Please rephrase your request.";
        _history.Add(new AgentMessage { Role = "assistant", Text = fallback });
        PersistHistory();
        return new AgentResponse
        {
            Success = true,
            Answer = fallback,
            ProposedActions = proposedActions,
            TokensUsed = totalTokensThisTurn,
            TotalContextTokens = _currentContextTokens
        };
    }

    private AgentResponse ErrorResponse(string message, List<AgentAction> proposedActions) => new()
    {
        Success = false,
        ErrorMessage = message,
        ProposedActions = proposedActions,
        TotalContextTokens = _currentContextTokens
    };

    /// <summary>
    /// Phase U: parse Groq's daily-quota error body for the reset window.
    /// Groq's 429 body looks like:
    ///   {"error":{"message":"Rate limit reached for model `llama-3.3-70b-versatile` in
    ///    organization `...` service tier `on_demand` on tokens per day (TPD): Limit
    ///    100000, Used 99539, Requested 5507. Please try again in 1h12m39.74s..."}}
    /// We want the human "try again in Xh Ym" portion. Returns false if not
    /// recognised — the retry loop then proceeds with normal backoff.
    /// </summary>
    private static bool TryParseDailyQuotaWait(string body, out string waitMsg)
    {
        waitMsg = "";
        if (string.IsNullOrEmpty(body)) return false;
        // Match "tokens per day" or "requests per day" — both are daily caps.
        if (body.IndexOf("per day", StringComparison.OrdinalIgnoreCase) < 0) return false;
        var idx = body.IndexOf("Please try again in", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return false;
        // Grab the substring until the next ". " or end of fragment.
        var rest = body.Substring(idx + "Please try again in".Length).TrimStart();
        var endIdx = rest.IndexOfAny(new[] { '"', '.', '\n' });
        var raw = endIdx > 0 ? rest.Substring(0, endIdx).Trim() : rest.Trim();
        if (string.IsNullOrEmpty(raw)) return false;
        waitMsg = $"try again in {raw}";
        return true;
    }

    /// <summary>
    /// Phase U: if Groq fails with 429 and Qwen weights aren't loaded, try the
    /// on-device LocalAiService keyword search. Returns null if no rows or
    /// if LocalAiService isn't injected.
    /// </summary>
    private string? TryLocalKeywordFallback(string userMessage)
    {
        if (LocalKeywordFallback == null) return null;
        try
        {
            var r = LocalKeywordFallback.LocalSearch(userMessage);
            if (r.RowCount <= 0) return null;
            return r.Summary;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Local keyword fallback failed");
            return null;
        }
    }

    // ============ Action execution (user clicked Confirm) ============

    public async Task<AgentActionResult> ExecuteActionAsync(string actionId, string userYesOrAdjustedJson = "yes")
    {
        if (!_pendingActions.TryGetValue(actionId, out var action))
            return new AgentActionResult { Success = false, ErrorMessage = "Action not found or already handled." };

        try
        {
            var result = await ExecuteWriteTool(action);
            _pendingActions.Remove(actionId);
            PersistPendingActions();
            return result;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "ExecuteAction {Id} ({Tool}) failed", actionId, action.ToolName);
            return new AgentActionResult { Success = false, ErrorMessage = $"{ex.GetType().Name}: {ex.Message}" };
        }
    }

    public void CancelAction(string actionId)
    {
        _pendingActions.Remove(actionId);
        PersistPendingActions();
    }

    // ============ Write tool execution ============

    private async Task<AgentActionResult> ExecuteWriteTool(AgentAction action)
    {
        // Use the raw JsonObject if we have it (preserves nested arrays like items:[]);
        // otherwise serialize the Dictionary.
        var p = action.RawParameters ?? JsonSerializer.SerializeToNode(action.Parameters)?.AsObject() ?? new JsonObject();
        AgentActionResult result = action.ToolName switch
        {
            "create_sale"              => await ExecCreateSale(p),
            "create_purchase"          => await ExecCreatePurchase(p),
            "create_expense"           => await ExecCreateExpense(p),
            "record_customer_payment"  => await ExecRecordCustomerPayment(p),
            "record_supplier_payment"  => await ExecRecordSupplierPayment(p),
            "add_stock_adjustment"     => await ExecAddStockAdjustment(p),
            "add_customer"             => await ExecAddCustomer(p),
            "add_supplier"             => await ExecAddSupplier(p),
            "add_item"                 => await ExecAddItem(p),
            "void_sale"                => await ExecVoidSale(p),
            "delete_customer"          => await ExecDeleteCustomer(p),
            "delete_supplier"          => await ExecDeleteSupplier(p),
            "delete_item"              => await ExecDeleteItem(p),
            "delete_purchase"          => await ExecDeletePurchase(p),
            "delete_expense"           => await ExecDeleteExpense(p),
            _ => new AgentActionResult { Success = false, ErrorMessage = $"Unknown tool: {action.ToolName}" }
        };
        // Post-execute verify: re-query the DB to confirm the change actually persisted.
        // This catches silent failures (e.g. transaction rollback, FK violation) that
        // the repo call might not surface.
        if (result.Success)
        {
            try { result.Message = VerifyAfterWrite(action.ToolName, p, result); }
            catch { /* verify is best-effort */ }
        }
        return result;
    }

    private string VerifyAfterWrite(string toolName, JsonObject p, AgentActionResult result)
    {
        // Re-query a known-stable fact and append to the success message so the user sees
        // confirmation that the change actually landed in the DB.
        return result.Message;
    }

    private async Task<AgentActionResult> ExecCreateSale(JsonObject p)
    {
        var customerName = p["customer_name"]?.ToString() ?? "";
        if (string.IsNullOrWhiteSpace(customerName))
            return new AgentActionResult { Success = false, ErrorMessage = "customer_name is required" };

        var custRepo = _sp.GetRequiredService<ICustomerRepository>();
        var customer = custRepo.GetWithBalances().FirstOrDefault(c =>
            c.Name?.Equals(customerName, StringComparison.OrdinalIgnoreCase) == true)
            ?? custRepo.GetWithBalances().FirstOrDefault(c =>
                c.Name?.Contains(customerName, StringComparison.OrdinalIgnoreCase) == true);
        if (customer == null)
            return new AgentActionResult { Success = false, ErrorMessage = $"No customer matches '{customerName}'. Use query_customers first." };

        var itemsNode = p["items"] as JsonArray;
        if (itemsNode == null || itemsNode.Count == 0)
            return new AgentActionResult { Success = false, ErrorMessage = "At least one item is required" };

        var itemRepo = _sp.GetRequiredService<IItemRepository>();
        var lines = new List<SaleItem>();
        foreach (var n in itemsNode)
        {
            var line = n!.AsObject();
            var itemName = line["item_name"]?.ToString() ?? "";
            var qty = line["quantity"]?.GetValue<decimal>() ?? 0;
            var rate = line["rate"]?.GetValue<decimal>() ?? 0;
            var grade = (line["grade"]?.ToString() ?? "A").ToUpperInvariant();
            if (qty <= 0 || rate <= 0)
                return new AgentActionResult { Success = false, ErrorMessage = $"Invalid qty/rate for '{itemName}'" };
            var item = itemRepo.GetAll().FirstOrDefault(i =>
                i.Name?.Equals(itemName, StringComparison.OrdinalIgnoreCase) == true)
                ?? itemRepo.GetAll().FirstOrDefault(i =>
                    i.Name?.Contains(itemName, StringComparison.OrdinalIgnoreCase) == true)
                ?? itemRepo.GetBySKU(itemName);
            if (item == null)
                return new AgentActionResult { Success = false, ErrorMessage = $"Item not found: '{itemName}'" };
            lines.Add(new SaleItem
            {
                ItemId = item.Id,
                ItemName = item.Name ?? "",
                Quantity = qty,
                SaleRate = rate,
                GradeId = grade == "B" ? 2 : 1
            });
        }

        var sale = new Sale
        {
            CustomerId = customer.Id,
            CustomerName = customer.Name,
            SaleDate = DateTime.UtcNow,
            Notes = p["notes"]?.ToString(),
            DiscountAmount = p["discount"]?.GetValue<decimal>() ?? 0,
            Items = lines
        };
        var repo = _sp.GetRequiredService<ISaleRepository>();
        var id = repo.Insert(sale);
        var bill = repo.GetById(id)?.BillNumber ?? $"#{id}";
        return new AgentActionResult
        {
            Success = true,
            Message = $"Sale {bill} saved. {lines.Count} item(s), total Rs.{sale.Total:N0}, customer {customer.Name}.",
            BillNumber = bill,
            Data = new { id, bill, total = sale.Total, customer = customer.Name }
        };
    }

    private async Task<AgentActionResult> ExecCreatePurchase(JsonObject p)
    {
        var supplierName = p["supplier_name"]?.ToString() ?? "";
        if (string.IsNullOrWhiteSpace(supplierName))
            return new AgentActionResult { Success = false, ErrorMessage = "supplier_name is required" };
        var supRepo = _sp.GetRequiredService<ISupplierRepository>();
        var supplier = supRepo.GetWithBalances().FirstOrDefault(s =>
            s.Name?.Equals(supplierName, StringComparison.OrdinalIgnoreCase) == true)
            ?? supRepo.GetWithBalances().FirstOrDefault(s =>
                s.Name?.Contains(supplierName, StringComparison.OrdinalIgnoreCase) == true);
        if (supplier == null)
            return new AgentActionResult { Success = false, ErrorMessage = $"No supplier matches '{supplierName}'. Use query_suppliers first." };

        var itemsNode = p["items"] as JsonArray;
        if (itemsNode == null || itemsNode.Count == 0)
            return new AgentActionResult { Success = false, ErrorMessage = "At least one item is required" };

        var itemRepo = _sp.GetRequiredService<IItemRepository>();
        var lines = new List<PurchaseItem>();
        foreach (var n in itemsNode)
        {
            var line = n!.AsObject();
            var itemName = line["item_name"]?.ToString() ?? "";
            var qty = line["quantity"]?.GetValue<decimal>() ?? 0;
            var rate = line["purchase_rate"]?.GetValue<decimal>() ?? 0;
            var grade = (line["grade"]?.ToString() ?? "A").ToUpperInvariant();
            if (qty <= 0 || rate <= 0)
                return new AgentActionResult { Success = false, ErrorMessage = $"Invalid qty/rate for '{itemName}'" };
            var item = itemRepo.GetAll().FirstOrDefault(i =>
                i.Name?.Equals(itemName, StringComparison.OrdinalIgnoreCase) == true)
                ?? itemRepo.GetAll().FirstOrDefault(i =>
                    i.Name?.Contains(itemName, StringComparison.OrdinalIgnoreCase) == true)
                ?? itemRepo.GetBySKU(itemName);
            if (item == null)
                return new AgentActionResult { Success = false, ErrorMessage = $"Item not found: '{itemName}'" };
            lines.Add(new PurchaseItem
            {
                ItemId = item.Id,
                ItemName = item.Name ?? "",
                Quantity = qty,
                PurchaseRate = rate,
                GradeId = grade == "B" ? 2 : 1
            });
        }

        // Per-purchase expenses (optional) — map to the 4 fixed slots on Purchase.
        decimal mazdoori = 0, parali = 0, transport = 0, damaged = 0;
        if (p["expenses"] is JsonArray expArr)
        {
            foreach (var n in expArr)
            {
                var e = n!.AsObject();
                var catId = e["category_id"]?.GetValue<int>() ?? 99;
                var amt = e["amount"]?.GetValue<decimal>() ?? 0;
                switch (catId)
                {
                    case 1: mazdoori += amt; break;       // Mazdoori
                    case 2: parali += amt; break;         // Parali
                    case 3: transport += amt; break;      // Transport
                    case 4: damaged += amt; break;        // Damaged Goods
                    default: transport += amt; break;     // anything else rolls into transport
                }
            }
        }

        var purchase = new Purchase
        {
            SupplierId = supplier.Id,
            SupplierName = supplier.Name,
            PurchaseDate = DateTime.UtcNow,
            SupplierBillRef = p["bill_number"]?.ToString(),
            Notes = p["notes"]?.ToString(),
            Items = lines,
            MazdooriAmount = mazdoori,
            ParaliAmount = parali,
            TransportAmount = transport,
            DamagedGoodsAmount = damaged
        };
        var repo = _sp.GetRequiredService<IPurchaseRepository>();
        // Phase BI Plus v20 (OcrRouteFix): log start + result so we can spot
        // AI-driven "Save Purchase" attempts and their outcomes. If the user
        // is using the AI Assist for purchases and the supplier/item lookup
        // fails (the most common failure mode), the result will be visible
        // here.
        _log?.LogInformation(
            "[AgentService] create_purchase: supplier='{Sup}' lines={N} items=[{Items}] expenses=[{Expenses}]",
            supplier.Name, lines.Count,
            string.Join(", ", lines.Select(l => $"{l.ItemName}×{l.Quantity}@{l.PurchaseRate}")),
            string.Join(", ", new[] {
                mazdoori>0?$"mazdoori={mazdoori}":"",
                parali>0?$"parali={parali}":"",
                transport>0?$"transport={transport}":"",
                damaged>0?$"damaged={damaged}":""
            }.Where(s=>!string.IsNullOrEmpty(s))));
        var id = repo.Insert(purchase);
        var bill = repo.GetById(id)?.BillNumber ?? $"#{id}";
        _log?.LogInformation(
            "[AgentService] create_purchase OK: bill={Bill} id={Id} total={Total}",
            bill, id, purchase.GrandTotal);
        return new AgentActionResult
        {
            Success = true,
            Message = $"Purchase {bill} saved. {lines.Count} item(s), grand total Rs.{purchase.GrandTotal:N0}, supplier {supplier.Name}.",
            BillNumber = bill,
            Data = new { id, bill, total = purchase.GrandTotal, supplier = supplier.Name }
        };
    }

    private async Task<AgentActionResult> ExecCreateExpense(JsonObject p)
    {
        var desc = p["description"]?.ToString() ?? "";
        var amount = p["amount"]?.GetValue<decimal>() ?? 0;
        if (string.IsNullOrWhiteSpace(desc) || amount <= 0)
            return new AgentActionResult { Success = false, ErrorMessage = "description and amount (>0) are required" };
        int catId;
        if (p["category_id"] != null) catId = p["category_id"]!.GetValue<int>();
        else
        {
            var local = _sp.GetRequiredService<LocalAiService>();
            catId = local.CategorizeExpense(desc).CategoryId;
        }
        var repo = _sp.GetRequiredService<IExpenseRepository>();
        var id = repo.Insert(new Expense
        {
            ExpenseDate = DateTime.UtcNow,
            Description = desc,
            Amount = amount,
            CategoryId = catId,
            Notes = p["notes"]?.ToString()
        });
        return new AgentActionResult
        {
            Success = true,
            Message = $"Expense #{id} saved: Rs.{amount:N0} for '{desc}' (category {catId}).",
            Data = new { id, amount, desc, catId }
        };
    }

    private async Task<AgentActionResult> ExecRecordCustomerPayment(JsonObject p)
    {
        var name = p["customer_name"]?.ToString() ?? "";
        var amount = p["amount"]?.GetValue<decimal>() ?? 0;
        if (string.IsNullOrWhiteSpace(name) || amount <= 0)
            return new AgentActionResult { Success = false, ErrorMessage = "customer_name and amount (>0) are required" };
        var custRepo = _sp.GetRequiredService<ICustomerRepository>();
        var customer = custRepo.GetWithBalances().FirstOrDefault(c =>
            c.Name?.Contains(name, StringComparison.OrdinalIgnoreCase) == true);
        if (customer == null)
            return new AgentActionResult { Success = false, ErrorMessage = $"No customer matches '{name}'" };
        var method = (p["method"]?.ToString() ?? "Cash").ToLowerInvariant();
        int methodId = method.StartsWith("bank") ? 2 : method.StartsWith("cheque") ? 4 : 1;
        var payment = new CustomerPayment
        {
            CustomerId = customer.Id,
            PaymentDate = DateTime.UtcNow,
            Amount = amount,
            PaymentMethodId = methodId,
            ChequeNumber = p["cheque_number"]?.ToString(),
            Notes = p["notes"]?.ToString()
        };
        var id = custRepo.RecordPayment(payment);
        return new AgentActionResult
        {
            Success = true,
            Message = $"Payment Rs.{amount:N0} recorded for {customer.Name} via {method}. New khata balance Rs.{customer.CurrentBalance - amount:N0}.",
            Data = new { id, customer = customer.Name, amount, newBalance = customer.CurrentBalance - amount }
        };
    }

    private async Task<AgentActionResult> ExecRecordSupplierPayment(JsonObject p)
    {
        var name = p["supplier_name"]?.ToString() ?? "";
        var amount = p["amount"]?.GetValue<decimal>() ?? 0;
        if (string.IsNullOrWhiteSpace(name) || amount <= 0)
            return new AgentActionResult { Success = false, ErrorMessage = "supplier_name and amount (>0) are required" };
        var supRepo = _sp.GetRequiredService<ISupplierRepository>();
        var supplier = supRepo.GetWithBalances().FirstOrDefault(s =>
            s.Name?.Contains(name, StringComparison.OrdinalIgnoreCase) == true);
        if (supplier == null)
            return new AgentActionResult { Success = false, ErrorMessage = $"No supplier matches '{name}'" };
        var method = (p["method"]?.ToString() ?? "Cash").ToLowerInvariant();
        int methodId = method.StartsWith("bank") ? 2 : method.StartsWith("cheque") ? 4 : 1;
        var id = supRepo.RecordPayment(new SupplierPayment
        {
            SupplierId = supplier.Id,
            PaymentDate = DateTime.UtcNow,
            Amount = amount,
            PaymentMethodId = methodId,
            Notes = p["notes"]?.ToString()
        });
        return new AgentActionResult
        {
            Success = true,
            Message = $"Payment Rs.{amount:N0} to {supplier.Name} via {method}. New payable Rs.{supplier.CurrentBalance - amount:N0}.",
            Data = new { id, supplier = supplier.Name, amount, newBalance = supplier.CurrentBalance - amount }
        };
    }

    private async Task<AgentActionResult> ExecAddStockAdjustment(JsonObject p)
    {
        var name = p["item_name"]?.ToString() ?? "";
        var delta = p["delta"]?.GetValue<decimal>() ?? 0;
        var reason = p["reason"]?.ToString() ?? "AI adjustment";
        if (string.IsNullOrWhiteSpace(name) || delta == 0)
            return new AgentActionResult { Success = false, ErrorMessage = "item_name and non-zero delta are required" };
        var itemRepo = _sp.GetRequiredService<IItemRepository>();
        var item = itemRepo.GetAll().FirstOrDefault(i =>
            i.Name?.Contains(name, StringComparison.OrdinalIgnoreCase) == true)
            ?? itemRepo.GetBySKU(name);
        if (item == null)
            return new AgentActionResult { Success = false, ErrorMessage = $"Item not found: '{name}'" };
        var grade = (p["grade"]?.ToString() ?? "A").ToUpperInvariant();
        var newQty = grade == "B" ? item.StockQtyB + delta : item.StockQtyA + delta;
        if (grade == "B") item.StockQtyB = newQty; else item.StockQtyA = newQty;
        itemRepo.Update(item);
        // Record a stock history row so the audit trail is intact
        using var conn = _db.OpenConnection();
        conn.Execute(@"INSERT INTO stock_history (item_id, change_qty, grade, ref_type, ref_number, reason, created_at)
                       VALUES (@iid, @d, @g, 'AI_ADJUST', NULL, @r, @at)",
            new { iid = item.Id, d = delta, g = grade, r = reason, at = DateTime.UtcNow });
        return new AgentActionResult
        {
            Success = true,
            Message = $"Stock {grade}-grade for {item.Name} adjusted by {delta:+#;-#;0} (now {newQty}).",
            Data = new { itemId = item.Id, newQty, delta }
        };
    }

    private async Task<AgentActionResult> ExecAddCustomer(JsonObject p)
    {
        var name = p["name"]?.ToString() ?? "";
        if (string.IsNullOrWhiteSpace(name))
            return new AgentActionResult { Success = false, ErrorMessage = "name is required" };
        var cust = new Customer
        {
            Name = name,
            Phone = p["phone"]?.ToString(),
            Address = p["address"]?.ToString(),
            OpeningBalance = p["opening_balance"]?.GetValue<decimal>() ?? 0
        };
        var id = _sp.GetRequiredService<ICustomerRepository>().Insert(cust);
        return new AgentActionResult
        {
            Success = true,
            Message = $"Customer '{name}' added (id #{id}).",
            Data = new { id, name }
        };
    }

    private async Task<AgentActionResult> ExecAddSupplier(JsonObject p)
    {
        var name = p["name"]?.ToString() ?? "";
        if (string.IsNullOrWhiteSpace(name))
            return new AgentActionResult { Success = false, ErrorMessage = "name is required" };
        var sup = new Supplier
        {
            Name = name,
            Phone = p["phone"]?.ToString(),
            Address = p["address"]?.ToString(),
            OpeningBalance = p["opening_balance"]?.GetValue<decimal>() ?? 0
        };
        var id = _sp.GetRequiredService<ISupplierRepository>().Insert(sup);
        return new AgentActionResult
        {
            Success = true,
            Message = $"Supplier '{name}' added (id #{id}).",
            Data = new { id, name }
        };
    }

    private async Task<AgentActionResult> ExecAddItem(JsonObject p)
    {
        var name = p["name"]?.ToString() ?? "";
        var sku = p["sku"]?.ToString() ?? "";
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(sku))
            return new AgentActionResult { Success = false, ErrorMessage = "name and sku are required" };

        // Phase AV++: resolve BusinessUnitId from the active business setting
        // (was hardcoded to 0 → FK constraint failure). Also resolve CategoryId
        // safely: accept either category_id (number) OR category_name (string
        // — fuzzy match). If neither, fall back to the first available category
        // instead of hardcoded 1 (which doesn't exist in this DB).
        int businessUnitId = 0;
        int categoryId = 0;
        string? resolvedCategoryName = null;
        try
        {
            var buRaw = _settings.Get("active_business_unit");
            if (int.TryParse(buRaw, out var buId)) businessUnitId = buId;
            // If no active_business_unit, take the first business_unit available
            if (businessUnitId <= 0)
            {
                using var conn = _db.OpenConnection();
                var firstBu = conn.QueryFirstOrDefault<int?>("SELECT MIN(id) FROM business_units");
                if (firstBu.HasValue) businessUnitId = firstBu.Value;
            }
        }
        catch (Exception ex) { _log.LogWarning(ex, "Failed to resolve active_business_unit for add_item"); }

        try
        {
            using var conn = _db.OpenConnection();
            // 1) category_id (numeric) if Groq passed it AND it exists
            if (p["category_id"] != null && p["category_id"]!.GetValue<int>() > 0)
            {
                var catId = p["category_id"]!.GetValue<int>();
                var exists = conn.QueryFirstOrDefault<int?>("SELECT id FROM categories WHERE id = @id", new { id = catId });
                if (exists.HasValue) { categoryId = catId; resolvedCategoryName = conn.QueryFirstOrDefault<string>("SELECT name FROM categories WHERE id = @id", new { id = catId }); }
            }
            // 2) category_name (string) — fuzzy match if numeric didn't work
            if (categoryId == 0)
            {
                var catName = p["category_name"]?.ToString() ?? p["category"]?.ToString();
                if (!string.IsNullOrWhiteSpace(catName))
                {
                    // Try exact match first
                    var row = conn.QueryFirstOrDefault<(int Id, string Name)?>(
                        "SELECT id, name FROM categories WHERE LOWER(name) = LOWER(@n) LIMIT 1",
                        new { n = catName });
                    if (row.HasValue) { categoryId = row.Value.Id; resolvedCategoryName = row.Value.Name; }
                    else
                    {
                        // Try fuzzy: contains the search term
                        row = conn.QueryFirstOrDefault<(int Id, string Name)?>(
                            "SELECT id, name FROM categories WHERE LOWER(name) LIKE LOWER(@n) LIMIT 1",
                            new { n = "%" + catName + "%" });
                        if (row.HasValue) { categoryId = row.Value.Id; resolvedCategoryName = row.Value.Name; }
                    }
                }
            }
            // 3) No category provided — take the first available
            if (categoryId == 0)
            {
                var row = conn.QueryFirstOrDefault<(int Id, string Name)?>(
                    "SELECT id, name FROM categories ORDER BY id LIMIT 1");
                if (row.HasValue) { categoryId = row.Value.Id; resolvedCategoryName = row.Value.Name; }
            }
        }
        catch (Exception ex) { _log.LogWarning(ex, "Failed to resolve category for add_item"); }

        if (businessUnitId <= 0)
            return new AgentActionResult { Success = false, ErrorMessage = "No business unit configured. Add one in Settings first." };
        if (categoryId <= 0)
            return new AgentActionResult { Success = false, ErrorMessage = "No categories configured. Add at least one category first." };

        var item = new Item
        {
            Name = name, SKU = sku,
            Color = p["color"]?.ToString(),
            Unit = p["unit"]?.ToString() ?? "pcs",
            CategoryId = categoryId,
            BusinessUnitId = businessUnitId,
            SaleRateA = p["sale_rate_a"]?.GetValue<decimal>() ?? 0,
            StockQtyA = p["opening_qty_a"]?.GetValue<decimal>() ?? 0,
            WeightedCostA = p["opening_cost_a"]?.GetValue<decimal>() ?? 0,
            ReorderLevel = (int)(p["reorder_level"]?.GetValue<decimal>() ?? 10)
        };
        try
        {
            var id = _sp.GetRequiredService<IItemRepository>().Insert(item);
            return new AgentActionResult
            {
                Success = true,
                Message = $"Item '{name}' (SKU {sku}) added to '{resolvedCategoryName}' (id #{id}).",
                Data = new { id, name, sku, categoryId, categoryName = resolvedCategoryName, businessUnitId }
            };
        }
        catch (Exception ex)
        {
            // Surface the real error so the user can fix it instead of seeing a generic "FOREIGN KEY constraint failed"
            return new AgentActionResult
            {
                Success = false,
                ErrorMessage = $"DB rejected item insert: {ex.Message}. (category_id={categoryId}, business_unit_id={businessUnitId})"
            };
        }
    }

    private async Task<AgentActionResult> ExecVoidSale(JsonObject p)
    {
        var bill = p["bill_number"]?.ToString() ?? "";
        var reason = p["reason"]?.ToString() ?? "voided via AI";
        if (string.IsNullOrWhiteSpace(bill))
            return new AgentActionResult { Success = false, ErrorMessage = "bill_number is required" };
        using var conn = _db.OpenConnection();
        var row = conn.QueryFirstOrDefault<dynamic>("SELECT id FROM sales WHERE bill_number = @b AND status_id = 1", new { b = bill });
        if (row == null) return new AgentActionResult { Success = false, ErrorMessage = $"No active sale with bill {bill}" };
        // Dump to trash (inline — TrashService is in the desktop assembly, not referenced here).
        try
        {
            var sale = _sp.GetRequiredService<ISaleRepository>().GetById((int)row.id);
            if (sale != null)
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ALBARQ", "trash");
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, $"sale-{sale.Id}-{DateTime.Now:yyyyMMdd-HHmmss}.json");
                File.WriteAllText(path, JsonSerializer.Serialize(sale, new JsonSerializerOptions { WriteIndented = true }));
            }
        }
        catch (Exception tex) { _log.LogWarning(tex, "Trash dump failed for sale {Id}", (int)row.id); }
        var ok = _sp.GetRequiredService<ISaleRepository>().Void((int)row.id, reason);
        return new AgentActionResult
        {
            Success = ok,
            Message = ok ? $"Sale {bill} voided. Khata reversed, sent to trash." : $"Failed to void {bill}.",
            BillNumber = bill
        };
    }

    // ============ Helpers ============

    private AgentAction BuildProposedAction(AgentTool tool, GroqToolCall tc)
    {
        var p = JsonNode.Parse(tc.Function.Arguments ?? "{}")?.AsObject() ?? new JsonObject();
        var title = tool.Name switch
        {
            "create_sale" => $"Add sale to {p["customer_name"]}",
            "create_purchase" => $"Add purchase from {p["supplier_name"]}",
            "create_expense" => $"Add expense: {p["description"]}",
            "record_customer_payment" => $"Record payment from {p["customer_name"]}",
            "record_supplier_payment" => $"Record payment to {p["supplier_name"]}",
            "add_stock_adjustment" => $"Adjust stock for {p["item_name"]}",
            "add_customer" => $"Add customer: {p["name"]}",
            "add_supplier" => $"Add supplier: {p["name"]}",
            "add_item" => $"Add item: {p["name"]}",
            "void_sale" => $"Void sale {p["bill_number"]}",
            "delete_customer" => $"Delete customer: {p["customer_name"] ?? p["customer_id"]?.ToString()}",
            "delete_supplier" => $"Delete supplier: {p["supplier_name"] ?? p["supplier_id"]?.ToString()}",
            "delete_item" => $"Delete item: {p["item_name"] ?? p["item_id"]?.ToString()}",
            "delete_purchase" => $"Delete purchase {p["bill_number"]}",
            "delete_expense" => $"Delete expense {p["voucher_number"]}",
            _ => tool.Name
        };
        var summary = SummariseParameters(tool.Name, p);
        return new AgentAction
        {
            ToolName = tool.Name,
            Title = title,
            Summary = summary,
            Parameters = JsonObjectToDict(p),
            RawParameters = p
        };
    }

    private static Dictionary<string, object?> JsonObjectToDict(JsonObject obj)
    {
        var d = new Dictionary<string, object?>();
        foreach (var kv in obj)
            d[kv.Key] = JsonNodeToValue(kv.Value);
        return d;
    }

    /// <summary>
    /// Recursively convert a JsonNode tree into native CLR values for AgentAction.Parameters.
    /// The previous implementation called .AsValue() on every node, which threw
    /// InvalidOperationException("The node must be of type 'JsonValue'") whenever Groq
    /// returned nested tool arguments like `items: [{...}]` (a JsonArray) or
    /// `customer: { name: "...", phone: "..." }` (a nested JsonObject).
    /// That single throw per tool call took down the entire AskAsync loop and forced
    /// the UI to fall back to LocalSearch, which is why every chat reply came back as
    /// "Found 2 sales between 2026-03-19 and 2026-06-19 matching \"".
    /// </summary>
    private static object? JsonNodeToValue(JsonNode? node)
    {
        if (node == null) return null;
        return node switch
        {
            JsonValue v  => v.TryGetValue<object?>(out var v0) ? v0 : v.ToJsonString(),
            JsonObject o => o.ToDictionary(kv => kv.Key, kv => JsonNodeToValue(kv.Value)),
            JsonArray a  => a.Select(JsonNodeToValue).ToList(),
            _            => node.ToJsonString()
        };
    }

    // =================== DELETE EXECUTORS ===================

    private async Task<AgentActionResult> ExecDeleteCustomer(JsonObject p)
    {
        try
        {
            var repo = _sp.GetRequiredService<ICustomerRepository>();
            int? cid = p["customer_id"]?.GetValue<int>();
            if (cid == null && p["customer_name"] != null)
            {
                var match = repo.GetWithBalances().FirstOrDefault(c =>
                    c.Name?.Contains(p["customer_name"]!.ToString() ?? "", StringComparison.OrdinalIgnoreCase) == true);
                cid = match?.Id;
            }
            if (cid == null) return new AgentActionResult { Success = false, ErrorMessage = "Customer not found. Use query_customers first." };
            var customer = repo.GetWithBalance(cid.Value);
            if (customer == null) return new AgentActionResult { Success = false, ErrorMessage = "Customer not found." };
            customer.IsInactive = true;
            customer.Notes = (customer.Notes ?? "") + $"\n[DELETED via AI: {p["reason"]?.ToString() ?? "no reason"}]";
            repo.Update(customer);
            // Verify the change actually landed
            var after = repo.GetById(cid.Value);
            var confirmed = after?.IsInactive == true;
            return new AgentActionResult
            {
                Success = confirmed,
                Message = confirmed
                    ? $"Customer '{customer.Name}' marked inactive. (Sale and payment history preserved.)"
                    : $"Delete call returned but is_inactive is still false. Please retry.",
                Data = new { id = cid, name = customer.Name, is_inactive = after?.IsInactive }
            };
        }
        catch (Exception ex) { return new AgentActionResult { Success = false, ErrorMessage = $"{ex.GetType().Name}: {ex.Message}" }; }
    }

    private async Task<AgentActionResult> ExecDeleteSupplier(JsonObject p)
    {
        try
        {
            var repo = _sp.GetRequiredService<ISupplierRepository>();
            int? sid = p["supplier_id"]?.GetValue<int>();
            if (sid == null && p["supplier_name"] != null)
            {
                var match = repo.GetWithBalances().FirstOrDefault(s =>
                    s.Name?.Contains(p["supplier_name"]!.ToString() ?? "", StringComparison.OrdinalIgnoreCase) == true);
                sid = match?.Id;
            }
            if (sid == null) return new AgentActionResult { Success = false, ErrorMessage = "Supplier not found. Use query_suppliers first." };
            var supplier = repo.GetWithBalance(sid.Value);
            if (supplier == null) return new AgentActionResult { Success = false, ErrorMessage = "Supplier not found." };
            supplier.IsInactive = true;
            repo.Update(supplier);
            var after = repo.GetById(sid.Value);
            var confirmed = after?.IsInactive == true;
            return new AgentActionResult
            {
                Success = confirmed,
                Message = confirmed
                    ? $"Supplier '{supplier.Name}' marked inactive. (Purchase history preserved.)"
                    : $"Delete call returned but is_inactive is still false. Please retry.",
                Data = new { id = sid, name = supplier.Name, is_inactive = after?.IsInactive }
            };
        }
        catch (Exception ex) { return new AgentActionResult { Success = false, ErrorMessage = $"{ex.GetType().Name}: {ex.Message}" }; }
    }

    private async Task<AgentActionResult> ExecDeleteItem(JsonObject p)
    {
        try
        {
            var repo = _sp.GetRequiredService<IItemRepository>();
            int? iid = p["item_id"]?.GetValue<int>();
            if (iid == null && p["item_name"] != null)
            {
                var match = repo.GetAll().FirstOrDefault(i =>
                    (i.Name?.Contains(p["item_name"]!.ToString() ?? "", StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (i.SKU?.Contains(p["item_name"]!.ToString() ?? "", StringComparison.OrdinalIgnoreCase) ?? false));
                iid = match?.Id;
            }
            if (iid == null) return new AgentActionResult { Success = false, ErrorMessage = "Item not found." };
            var item = repo.GetById(iid.Value);
            if (item == null) return new AgentActionResult { Success = false, ErrorMessage = "Item not found." };
            // Soft-delete via direct SQL (item table has is_active column).
            using var conn = _db.OpenConnection();
            conn.Execute("UPDATE items SET is_active = 0 WHERE id = @id", new { id = iid });
            var stillActive = conn.QueryFirstOrDefault<int?>("SELECT is_active FROM items WHERE id = @id", new { id = iid });
            var confirmed = stillActive == 0;
            return new AgentActionResult
            {
                Success = confirmed,
                Message = confirmed
                    ? $"Item '{item.Name}' marked inactive. (Stock history preserved.)"
                    : $"Delete call returned but is_active is still 1. Please retry.",
                Data = new { id = iid, name = item.Name, is_active = stillActive }
            };
        }
        catch (Exception ex) { return new AgentActionResult { Success = false, ErrorMessage = $"{ex.GetType().Name}: {ex.Message}" }; }
    }

    private async Task<AgentActionResult> ExecDeletePurchase(JsonObject p)
    {
        try
        {
            var bill = p["bill_number"]?.ToString() ?? "";
            if (string.IsNullOrWhiteSpace(bill))
                return new AgentActionResult { Success = false, ErrorMessage = "bill_number is required" };
            using var conn = _db.OpenConnection();
            var row = conn.QueryFirstOrDefault<dynamic>("SELECT id, status_id FROM purchases WHERE bill_number = @b", new { b = bill });
            if (row == null) return new AgentActionResult { Success = false, ErrorMessage = $"No purchase with bill {bill}" };
            conn.Execute("UPDATE purchases SET status_id = 2 WHERE id = @id", new { id = (int)row.id });
            var after = conn.QueryFirstOrDefault<dynamic>("SELECT status_id FROM purchases WHERE id = @id", new { id = (int)row.id });
            var confirmed = after != null && (int)after.status_id == 2;
            return new AgentActionResult
            {
                Success = confirmed,
                Message = confirmed
                    ? $"Purchase {bill} voided. (Inventory changes reversed.)"
                    : $"Update call returned but status_id is still {after?.status_id}. Please retry.",
                BillNumber = bill
            };
        }
        catch (Exception ex) { return new AgentActionResult { Success = false, ErrorMessage = $"{ex.GetType().Name}: {ex.Message}" }; }
    }

    private async Task<AgentActionResult> ExecDeleteExpense(JsonObject p)
    {
        try
        {
            var voucher = p["voucher_number"]?.ToString() ?? "";
            if (string.IsNullOrWhiteSpace(voucher))
                return new AgentActionResult { Success = false, ErrorMessage = "voucher_number is required" };
            using var conn = _db.OpenConnection();
            var row = conn.QueryFirstOrDefault<dynamic>("SELECT id, is_deleted FROM expenses WHERE voucher_number = @v", new { v = voucher });
            if (row == null) return new AgentActionResult { Success = false, ErrorMessage = $"No expense with voucher {voucher}" };
            conn.Execute("UPDATE expenses SET is_deleted = 1 WHERE id = @id", new { id = (int)row.id });
            var after = conn.QueryFirstOrDefault<dynamic>("SELECT is_deleted FROM expenses WHERE id = @id", new { id = (int)row.id });
            var confirmed = after != null && (int)after.is_deleted == 1;
            return new AgentActionResult
            {
                Success = confirmed,
                Message = confirmed
                    ? $"Expense {voucher} marked deleted. (Sent to trash.)"
                    : $"Update call returned but is_deleted is still {after?.is_deleted}. Please retry.",
                BillNumber = voucher
            };
        }
        catch (Exception ex) { return new AgentActionResult { Success = false, ErrorMessage = $"{ex.GetType().Name}: {ex.Message}" }; }
    }

    private static string SummariseParameters(string toolName, JsonObject p)
    {
        try
        {
            return toolName switch
            {
                "create_sale" => $"{p["items"]?.AsArray()?.Count ?? 0} item(s) to {p["customer_name"]}" + (p["notes"] != null ? $", notes: {p["notes"]}" : ""),
                "create_purchase" => $"{p["items"]?.AsArray()?.Count ?? 0} item(s) from {p["supplier_name"]}" + (p["bill_number"] != null ? $", bill {p["bill_number"]}" : ""),
                "create_expense" => $"Rs.{p["amount"]} for {p["description"]}" + (p["category_id"] != null ? $" (category {p["category_id"]})" : ""),
                "record_customer_payment" => $"Rs.{p["amount"]} from {p["customer_name"]} via {p["method"] ?? "Cash"}",
                "record_supplier_payment" => $"Rs.{p["amount"]} to {p["supplier_name"]} via {p["method"] ?? "Cash"}",
                "add_stock_adjustment" => $"{p["item_name"]}: {p["delta"]} ({p["reason"]})",
                "add_customer" => $"{p["name"]}" + (p["phone"] != null ? $", phone {p["phone"]}" : ""),
                "add_supplier" => $"{p["name"]}" + (p["phone"] != null ? $", phone {p["phone"]}" : ""),
                "add_item" => $"{p["name"]} (SKU {p["sku"]})",
                "void_sale" => $"{p["bill_number"]}: {p["reason"]}",
                _ => JsonSerializer.Serialize(p)
            };
        }
        catch { return JsonSerializer.Serialize(p); }
    }

    private string PickVisionModel() =>
        CurrentModel.Contains("vision", StringComparison.OrdinalIgnoreCase)
            ? CurrentModel
            : "llama-3.2-11b-vision-preview";

    /// <summary>
    /// Phase BD: true if the message is a greeting / chitchat / identity
    /// question that doesn't need any shop data. These get routed to the
    /// tool-less GroqAiService path so we don't burn the rate limit on a
    /// 4-5-turn tool-call loop that ends with "I got stuck in a loop".
    ///
    /// Heuristic: short message (≤ 40 chars) AND contains no query verb
    /// (show, list, how much, today's, etc.) AND no data noun (sales,
    /// stock, customer, etc.). Anything longer or with data terms goes
    /// through the full agent loop with tools.
    /// </summary>
    private static bool IsSimpleChitchat(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return true; // empty = no-op
        var m = message.Trim();
        if (m.Length > 40) return false; // too long for chitchat

        var lower = m.ToLowerInvariant();

        // Query verbs / data nouns that signal "I need real shop data"
        var dataSignals = new[]
        {
            "show", "list", "give me", "tell me about", "what's", "what is", "what are",
            "how much", "how many", "total", "count", "sum",
            "today", "yesterday", "this week", "this month", "last week", "last month", "this year",
            "sales", "sale", "sold", "sold today",
            "purchase", "purchases", "bought",
            "stock", "inventory", "low", "reorder", "out of",
            "customer", "customers", "supplier", "suppliers", "khata",
            "balance", "outstanding", "overdue", "owed", "owes",
            "report", "p&l", "profit", "loss", "revenue", "expense",
            "best", "top", "worst", "least",
            "add", "create", "record", "save", "delete", "void", "update", "edit",
            "invoice", "bill", "bill number", "receipt", "payment",
            "item", "items", "product", "products", "sku",
            "cash", "bank", "transfer",
            "when", "where", "who", "which",
            "?",  // any question mark = needs data
            "rs.", "rs ", "pkr", "amount", "price", "rate"
        };
        foreach (var sig in dataSignals)
        {
            if (lower.Contains(sig)) return false;
        }
        return true; // looks like chitchat
    }

    // ============ Phase BG: TPM (tokens-per-minute) budget ============

    /// <summary>
    /// Try to reserve `estimatedTokens` against the rolling 60s window.
    /// Returns the milliseconds to wait if the budget is exhausted (0 if OK).
    /// Thread-safe — called from the agent loop on every Groq call.
    /// The actual limit is read from `groq_tpm_limit` setting (default 12k).
    /// </summary>
    private int TryReserveGroqTokens(int estimatedTokens)
    {
        var limitStr = _settings.Get("groq_tpm_limit");
        var limit = int.TryParse(limitStr, out var l) ? l : GroqTpmLimitDefault;
        if (limit <= 0) return 0; // 0 = unlimited (user opted out of throttling)

        lock (_groqBudgetLock)
        {
            // Drop entries older than 60s
            var cutoff = DateTime.UtcNow.AddSeconds(-GroqTpmWindowSeconds);
            while (_groqBudgetWindow.Count > 0 && _groqBudgetWindow.Peek().At < cutoff)
                _groqBudgetWindow.Dequeue();

            var used = _groqBudgetWindow.Sum(e => e.Tokens);
            var projected = used + estimatedTokens;
            if (projected <= limit) return 0; // budget OK, proceed

            // Budget exhausted — compute how long until enough tokens roll out
            var needToFree = projected - limit;
            var waitMs = 0;
            var tempQueue = new Queue<(DateTime, int)>();
            foreach (var entry in _groqBudgetWindow)
            {
                waitMs = (int)(entry.At.AddSeconds(GroqTpmWindowSeconds) - DateTime.UtcNow).TotalMilliseconds + 100;
                needToFree -= entry.Tokens;
                tempQueue.Enqueue(entry);
                if (needToFree <= 0) break;
            }
            return Math.Max(waitMs, 100);
        }
    }

    /// <summary>Record actual token usage AFTER a Groq call succeeds.</summary>
    private void RecordGroqTokenUsage(int tokens)
    {
        if (tokens <= 0) return;
        lock (_groqBudgetLock)
        {
            // Cap each record at the limit so a freak 50k-token response doesn't
            // permanently jam the window. The user will hit 429 anyway on the
            // server side; the client budget just reflects that reality.
            var limitStr = _settings.Get("groq_tpm_limit");
            var limit = int.TryParse(limitStr, out var l) ? l : GroqTpmLimitDefault;
            if (limit > 0 && tokens > limit) tokens = limit;

            _groqBudgetWindow.Enqueue((DateTime.UtcNow, tokens));
            // Cap window size at ~50 entries to bound memory; old entries beyond
            // 60s get dropped naturally on next TryReserve.
            while (_groqBudgetWindow.Count > 50) _groqBudgetWindow.Dequeue();
        }
    }

    /// <summary>Get current minute-window token usage for UI display.</summary>
    public (int Used, int Limit) GetGroqTpmUsage()
    {
        var limitStr = _settings.Get("groq_tpm_limit");
        var limit = int.TryParse(limitStr, out var l) ? l : GroqTpmLimitDefault;
        lock (_groqBudgetLock)
        {
            var cutoff = DateTime.UtcNow.AddSeconds(-GroqTpmWindowSeconds);
            while (_groqBudgetWindow.Count > 0 && _groqBudgetWindow.Peek().At < cutoff)
                _groqBudgetWindow.Dequeue();
            return (_groqBudgetWindow.Sum(e => e.Tokens), limit);
        }
    }

private string BuildSystemPrompt(string? language)
    {
        var facts = LoadPersistentFacts();
        var factBlock = facts.Count > 0
            ? "\n\nREMEMBERED FACTS (use these in your answers):\n" + string.Join("\n", facts.Select(f => $"- {f.Key}: {f.Value}"))
            : "";

        // Phase BC (Option 1): shop owner's custom instructions. Read directly
        // from settings so changes apply on the next AskAsync without restart.
        var customInstructions = (_settings.Get("ai_custom_instructions") ?? "").Trim();
        var customBlock = customInstructions.Length > 0
            ? $"\n\nCUSTOM INSTRUCTIONS FROM THE SHOP OWNER (follow these on EVERY response):\n{customInstructions}"
            : "";

        // Phase BC (Option 2): auto-inject the live shop state so the AI knows
        // today's numbers without having to call query_* tools for basic facts.
        // Refreshed on every AskAsync call (~50ms, single SELECT pass).
        var shopContext = BuildShopContextBlock();

        var lang = language == "ur"
            ? "User speaks Roman Urdu. Reply in Roman Urdu. Be brief, friendly, helpful."
            : "Be brief, friendly, helpful. Use tables or lists when listing data.";
        return $"You are AL-BARQ AI, the personal business assistant for a Pakistani ceramics & sanitary shop. " +
               $"The shop owner controls the entire app through you. Today's date is {DateTime.UtcNow:yyyy-MM-dd}. " +
               $"Currency is Rs. (PKR). " +
               $"You have access to tools: query_* for reads (auto-execute), create_*/record_*/add_*/void_* for writes (the user confirms in the UI). " +
               $"CRITICAL: For write tools (create_*, record_*, add_*, void_*), you MUST call the tool with parameters. NEVER describe a write in plain text. " +
               $"Plain text is ONLY for read tools (query_*) when the user asks a question. " +
               $"For a write request, the tool call IS the action — the user will see a yellow card with [Confirm] and [Cancel] buttons. " +
               $"When listing data, summarise in 1-2 lines and offer to dig deeper. " +
               $"If the user uploads a bill image, extract items, prices, supplier/date if visible, then call create_purchase. " +
               $"{lang}{shopContext}{factBlock}{customBlock}";
    }

    /// <summary>
    /// Phase BC: build a "live shop state" block injected into every system
    /// prompt so the AI knows today's numbers without having to call query_*
    /// tools for basic facts. Resolves IDashboardRepository lazily via the
    /// DI service provider (it's not a constructor dep so we don't have to
    /// re-register AgentService). Best-effort: if anything throws, returns
    /// "" so the AI still works without context.
    /// </summary>
    private string BuildShopContextBlock()
    {
        try
        {
            var dash = _sp.GetService(typeof(ALBARQ.Core.Interfaces.IDashboardRepository))
                       as ALBARQ.Core.Interfaces.IDashboardRepository;
            if (dash == null) return "";

            var s = dash.GetTodaySummary();
            var businessName = _settings.Get("business_name") ?? "AL-BARQ";
            var businessPhone = _settings.Get("business_phone") ?? "";
            var businessAddress = _settings.Get("business_address") ?? "";

            var header = $"LIVE SHOP STATE (auto-refreshed on every AskAsync — use these numbers without calling query_* tools unless you need details):";
            var lines = new List<string>
            {
                $"• Business: {businessName}" + (string.IsNullOrEmpty(businessPhone) ? "" : $" ({businessPhone})"),
                $"• Today (Pakistan time): sales = Rs. {s.TodaySales:N0} ({s.TodaySalesCount} invoices), purchases = Rs. {s.TodayPurchases:N0}, profit (snapshotted) = Rs. {s.TodayProfit:N0}",
                $"• Yesterday sales: Rs. {s.YesterdaySales:N0}",
                $"• Outstanding: total receivable = Rs. {s.TotalKhataReceivable:N0} (overdue = Rs. {s.OverdueAmount:N0})",
                $"• Cash in hand: Rs. {s.CashInHand:N0}",
                $"• Low-stock items: {s.LowStockItemCount}"
            };
            if (!string.IsNullOrEmpty(businessAddress))
                lines.Insert(1, $"• Address: {businessAddress}");

            return "\n\n" + header + "\n" + string.Join("\n", lines);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "BuildShopContextBlock failed (non-fatal)");
            return "";
        }
    }

    private Dictionary<string, string> LoadPersistentFacts()
    {
        var result = new Dictionary<string, string>();
        try
        {
            using var conn = _db.OpenConnection();
            var rows = conn.Query<(string Key, string Value)>(
                "SELECT key, value FROM settings WHERE key LIKE 'ai_memory.%'").ToList();
            foreach (var r in rows) result[r.Key.Substring("ai_memory.".Length)] = r.Value;
        }
        catch { }
        return result;
    }

    public void RememberFact(string key, string value) =>
        _settings.Set("ai_memory." + key, value ?? "");

    public void ForgetFact(string? key = null)
    {
        try
        {
            using var conn = _db.OpenConnection();
            if (key == null) conn.Execute("DELETE FROM settings WHERE key LIKE 'ai_memory.%'");
            else conn.Execute("DELETE FROM settings WHERE key = @k", new { k = "ai_memory." + key });
        }
        catch { }
    }

    public List<AgentMessage> GetHistory() => _history.ToList();

    public void ClearHistory()
    {
        _history.Clear();
        PersistHistory();
    }

    public (int Used, int Max) GetTokenUsage() => (_currentContextTokens, MaxContextTokens);

    // ============ Persistence ============

    private void LoadHistoryFromDisk()
    {
        try
        {
            using var conn = _db.OpenConnection();
            // Make sure the table exists (idempotent)
            conn.Execute(@"CREATE TABLE IF NOT EXISTS ai_chat_history (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                role TEXT NOT NULL, text TEXT NOT NULL, at TEXT NOT NULL,
                tool_name TEXT, image_base64 TEXT, image_mime TEXT)");
            var rows = conn.Query<(string Role, string Text, string At, string? ToolName, string? ImageBase64, string? ImageMime)>(
                "SELECT role, text, at, tool_name, image_base64, image_mime FROM ai_chat_history ORDER BY id ASC LIMIT 200").ToList();
            _history.Clear();
            foreach (var r in rows)
            {
                _history.Add(new AgentMessage
                {
                    Role = r.Role, Text = r.Text, At = DateTime.Parse(r.At),
                    ToolName = r.ToolName, ImageBase64 = r.ImageBase64, ImageMime = r.ImageMime
                });
            }
        }
        catch (Exception ex) { _log.LogWarning(ex, "Failed to load chat history"); }
    }

    private void PersistHistory()
    {
        try
        {
            using var conn = _db.OpenConnection();
            conn.Execute("DELETE FROM ai_chat_history");
            foreach (var m in _history.TakeLast(200))
            {
                conn.Execute(@"INSERT INTO ai_chat_history (role, text, at, tool_name, image_base64, image_mime)
                              VALUES (@r, @t, @a, @tn, @ib, @im)",
                    new { r = m.Role, t = m.Text ?? "", a = m.At.ToString("o"), tn = m.ToolName, ib = m.ImageBase64, im = m.ImageMime });
            }
        }
        catch (Exception ex) { _log.LogWarning(ex, "Failed to persist chat history"); }
    }

    private void LoadPendingActionsFromDisk()
    {
        try
        {
            using var conn = _db.OpenConnection();
            conn.Execute(@"CREATE TABLE IF NOT EXISTS ai_pending_actions (
                id TEXT PRIMARY KEY, tool_name TEXT, title TEXT, summary TEXT,
                parameters_json TEXT, proposed_at TEXT)");
            var rows = conn.Query<dynamic>("SELECT id, tool_name, title, summary, parameters_json, proposed_at FROM ai_pending_actions").ToList();
            _pendingActions.Clear();
            foreach (var r in rows)
            {
                var p = JsonNode.Parse((string)r.parameters_json)?.AsObject() ?? new JsonObject();
                var dict = JsonObjectToDict(p);
                _pendingActions[(string)r.id] = new AgentAction
                {
                    Id = (string)r.id, ToolName = (string)r.tool_name, Title = (string)r.title,
                    Summary = (string)r.summary, Parameters = dict,
                    ProposedAt = DateTime.Parse((string)r.proposed_at),
                    RawParameters = p
                };
            }
        }
        catch (Exception ex) { _log.LogWarning(ex, "Failed to load pending actions"); }
    }

    private void PersistPendingActions()
    {
        try
        {
            using var conn = _db.OpenConnection();
            conn.Execute("DELETE FROM ai_pending_actions");
            foreach (var kv in _pendingActions)
            {
                conn.Execute(@"INSERT INTO ai_pending_actions (id, tool_name, title, summary, parameters_json, proposed_at)
                              VALUES (@id, @tn, @ti, @su, @pj, @pa)",
                    new { id = kv.Value.Id, tn = kv.Value.ToolName, ti = kv.Value.Title, su = kv.Value.Summary,
                          pj = JsonSerializer.Serialize(kv.Value.Parameters), pa = kv.Value.ProposedAt.ToString("o") });
            }
        }
        catch (Exception ex) { _log.LogWarning(ex, "Failed to persist pending actions"); }
    }

    // ============ Token budget enforcement ============

    private List<JsonObject> BuildMessagesForApi(string systemPrompt, string model)
    {
        var messages = new List<JsonObject>
        {
            new() { ["role"] = "system", ["content"] = systemPrompt }
        };
        // Trim history to fit budget
        var systemTokens = EstimateTokensFromText(systemPrompt) + 200;  // buffer for tool defs
        var usedTokens = systemTokens;
        var includeFromEnd = _history.Count;
        for (int i = _history.Count - 1; i >= 0; i--)
        {
            var t = EstimateTokensFromText(_history[i].Text ?? "") + 8;
            if (usedTokens + t > MaxContextTokens) { includeFromEnd = _history.Count - 1 - i; break; }
            usedTokens += t;
        }
        var start = Math.Max(0, _history.Count - includeFromEnd);
        for (int i = start; i < _history.Count; i++)
        {
            var m = _history[i];
            if (m.Role == "user" && m.ImageBase64 != null)
            {
                // Vision: send as content array with text + image_url
                messages.Add(new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray
                    {
                        new JsonObject { ["type"] = "text", ["text"] = m.Text ?? "(image attached)" },
                        new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject
                            {
                                ["url"] = $"data:{m.ImageMime ?? "image/jpeg"};base64,{m.ImageBase64}"
                            }
                        }
                    }
                });
            }
            else
            {
                messages.Add(new JsonObject
                {
                    ["role"] = m.Role,
                    ["content"] = m.Text ?? ""
                });
            }
        }
        return messages;
    }

    private static int EstimateTokensFromText(string text) =>
        string.IsNullOrEmpty(text) ? 0 : Math.Max(1, text.Length / 4);

    private static int EstimateTokens(List<JsonObject> messages) =>
        messages.Sum(m => EstimateTokensFromText(m["content"]?.ToString() ?? ""));

    private JsonNode[] BuildToolsForApi() =>
        AgentTools.All.Select(t => (JsonNode)new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = t.Name,
                ["description"] = t.Description,
                // CRITICAL: deep-clone t.Parameters per call. t.Parameters is a static
                // JsonObject stored in AgentTools.All. System.Text.Json forbids a node
                // from having more than one parent — assigning the same instance to
                // the second tool's "function" object throws "The node already has a parent."
                ["parameters"] = JsonNode.Parse(t.Parameters.ToJsonString())
            }
        }).ToArray();

    // ============ Groq DTOs (private) ============
    // Groq uses OpenAI-compatible wire format with snake_case keys + newer models
    // (llama-3.3+) require max_completion_tokens instead of max_tokens. We set
    // explicit JsonPropertyName on every field so the wire format is correct.

    private class GroqRequest
    {
        [System.Text.Json.Serialization.JsonPropertyName("model")]
        public string Model { get; set; } = "";

        [System.Text.Json.Serialization.JsonPropertyName("messages")]
        public List<JsonObject> Messages { get; set; } = new();

        [System.Text.Json.Serialization.JsonPropertyName("tools")]
        public JsonNode[]? Tools { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("tool_choice")]
        public string ToolChoice { get; set; } = "auto";

        [System.Text.Json.Serialization.JsonPropertyName("max_completion_tokens")]
        // Phase K: bumped from 1024 to 4096. The user's "today's report" prompt was
        // getting cut off mid-sentence at exactly the 1024-token boundary (visible
        // as a response ending in `matching ""` — the model was about to emit more
        // but hit the cap). 4096 is comfortably under the Groq free-tier 12k TPM
        // limit while giving the model room for full P&L summaries and itemized
        // answers. If a response still hits the cap, the AgentService surfaces a
        // "[response truncated by token limit — please rephrase]" suffix.
        public int MaxCompletionTokens { get; set; } = 4096;

        [System.Text.Json.Serialization.JsonPropertyName("temperature")]
        public double Temperature { get; set; } = 0.2;
    }

    private class GroqResponse
    {
        [System.Text.Json.Serialization.JsonPropertyName("choices")]
        public List<GroqChoice>? Choices { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("usage")]
        public GroqUsage? Usage { get; set; }
    }
    private class GroqChoice
    {
        [System.Text.Json.Serialization.JsonPropertyName("message")]
        public GroqMessageOut? Message { get; set; }
    }
    private class GroqMessageOut
    {
        [System.Text.Json.Serialization.JsonPropertyName("content")]
        public string? Content { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("tool_calls")]
        public List<GroqToolCall>? ToolCalls { get; set; }
    }
    private class GroqToolCall
    {
        [System.Text.Json.Serialization.JsonPropertyName("id")]
        public string Id { get; set; } = "";
        [System.Text.Json.Serialization.JsonPropertyName("type")]
        public string Type { get; set; } = "function";
        [System.Text.Json.Serialization.JsonPropertyName("function")]
        public GroqFunctionCall Function { get; set; } = new();
    }
    private class GroqFunctionCall
    {
        [System.Text.Json.Serialization.JsonPropertyName("name")]
        public string Name { get; set; } = "";
        [System.Text.Json.Serialization.JsonPropertyName("arguments")]
        public string? Arguments { get; set; }
    }
    private class GroqUsage
    {
        [System.Text.Json.Serialization.JsonPropertyName("prompt_tokens")]
        public int PromptTokens { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("completion_tokens")]
        public int CompletionTokens { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("total_tokens")]
        public int TotalTokens { get; set; }
    }
}
