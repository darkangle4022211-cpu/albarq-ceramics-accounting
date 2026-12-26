using System;
using System.Collections.Generic;

namespace ALBARQ.Core.Interfaces;

/// <summary>
/// AI Agent — function-calling, memory, vision. Replaces the old IAiService
/// (keyword regex + plain text chat) with a real agent that can:
///   1. Read data (query_* tools)
///   2. Mutate data (create_* tools) — proposals are surfaced to the user
///      for confirmation before they hit the database
///   3. Read invoice images (vision model)
///   4. Remember context (session) and key facts (persistent)
///   5. Stay within a hard 10k-token context budget
///   6. Never crash the host UI — every tool wraps its work in try/catch
///      and returns errors as a normal chat message.
/// </summary>
public interface IAgentService
{
    /// <summary>Current model in use (text-only).</summary>
    string CurrentModel { get; }

    /// <summary>Whether the AI is enabled (settings.ai_enabled = "1" + key present).</summary>
    bool IsEnabled { get; }

    /// <summary>Set the active model. Persists to settings.ai_model.</summary>
    void SetModel(string model);

    /// <summary>Get the conversation history (for UI display).</summary>
    List<AgentMessage> GetHistory();

    /// <summary>Clear all conversation history.</summary>
    void ClearHistory();

    /// <summary>
    /// Phase F: optional callback the VM hooks to surface status messages
    /// (e.g. "⏳ Groq rate limit hit. Auto-retrying in 12s…") to the user during
    /// the rate-limit backoff. No-op if null.
    /// </summary>
    Action<string>? OnStatusUpdate { get; set; }

    /// <summary>
    /// Send a user message to the agent. The agent may call read tools automatically
    /// (queries) and propose write tools (which the user must confirm).
    /// </summary>
    /// <param name="userMessage">the user's text</param>
    /// <param name="imageBase64">optional image to attach (for OCR / visual analysis)</param>
    /// <param name="imageMimeType">optional MIME type for the image</param>
    /// <param name="language">UI language for the reply ("en" or "ur" — Roman Urdu)</param>
    Task<AgentResponse> AskAsync(string userMessage, string? imageBase64 = null, string? imageMimeType = null, string? language = "en");

    /// <summary>
    /// User confirmed (or modified) a proposed write action. Runs the tool and returns
    /// the result. Caller is expected to refresh the relevant view after Success.
    /// </summary>
    /// <param name="actionId">the action's id (from AgentAction.Id)</param>
    /// <param name="userYesOrAdjustedJson">
    /// the user's reply — either "yes" (confirm as-is) or an adjusted JSON body
    /// matching the tool's parameter schema
    /// </param>
    Task<AgentActionResult> ExecuteActionAsync(string actionId, string userYesOrAdjustedJson = "yes");

    /// <summary>User dismissed a proposed action (no execution).</summary>
    void CancelAction(string actionId);

    /// <summary>Permanently remember a fact about the shop (e.g. "default markup: 12%").</summary>
    void RememberFact(string key, string value);

    /// <summary>Forget one fact (or all if key is null).</summary>
    void ForgetFact(string? key = null);
}

/// <summary>
/// A single chat message. Role = "user" | "assistant" | "system" | "tool".
/// </summary>
public class AgentMessage
{
    public string Role { get; set; } = "user";   // user | assistant | system | tool
    public string Text { get; set; } = "";
    public DateTime At { get; set; } = DateTime.UtcNow;
    public string? ToolName { get; set; }        // populated for "tool" role
    public string? ImageBase64 { get; set; }     // for "user" messages with attached image
    public string? ImageMime { get; set; }
}

/// <summary>
/// The agent's response to one user turn. Contains the chat text plus any
/// proposed actions the user needs to confirm.
/// </summary>
public class AgentResponse
{
    public bool Success { get; set; } = true;
    public string Answer { get; set; } = "";                // user-facing reply
    public string? ErrorMessage { get; set; }                // when Success=false
    public List<AgentAction> ProposedActions { get; set; } = new();   // write tools, awaiting confirm
    public List<AgentChartData> Charts { get; set; } = new();
    public int TokensUsed { get; set; }                      // this turn
    public int TotalContextTokens { get; set; }              // current context size
}

/// <summary>
/// A write tool the agent wants to run. The UI shows this as a card with
/// [Confirm] [Cancel] buttons. On confirm, ExecuteActionAsync runs it.
/// </summary>
public class AgentAction
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string ToolName { get; set; } = "";              // e.g. "create_sale"
    public string Title { get; set; } = "";                 // e.g. "Add sale to Muhammad Aslam Traders"
    public string Summary { get; set; } = "";               // human-readable breakdown
    public Dictionary<string, object?> Parameters { get; set; } = new();
    public DateTime ProposedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Internal — set the raw parameter JsonObject that the LLM produced.
    /// Caller code reads <see cref="Parameters"/> as a dictionary.</summary>
    public System.Text.Json.Nodes.JsonObject? RawParameters { get; set; }
}

/// <summary>
/// Result of executing a confirmed action.
/// </summary>
public class AgentActionResult
{
    public bool Success { get; set; } = true;
    public string Message { get; set; } = "";               // e.g. "Sale S-000123 saved."
    public string? ErrorMessage { get; set; }
    public string? BillNumber { get; set; }                 // e.g. "S-000123"
    public object? Data { get; set; }                       // any structured payload
}

/// <summary>
/// Lightweight chart data the agent can attach to answers (sales trend, expense pie, etc).
/// </summary>
public class AgentChartData
{
    public string Type { get; set; } = "bar";               // bar | pie | line
    public string Title { get; set; } = "";
    public Dictionary<string, double> Series { get; set; } = new();
}
