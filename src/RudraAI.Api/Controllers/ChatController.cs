using System.Diagnostics;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RudraAI.Api.Data;
using RudraAI.Api.Entities;
using RudraAI.Api.Services;

namespace RudraAI.Api.Controllers;

public sealed record SendMessageRequest(string Content);
public sealed record CreateSessionRequest(Guid? ModelId, string? Title);
public sealed record UpdateSessionRequest(string? Title, bool? UseKnowledge, bool? IsArchived);

[ApiController]
[Route("api/chat")]
[Authorize]
public class ChatController(
    RudraDbContext db,
    LlamaClient llama,
    LlamaServerManager manager,
    SettingsService settingsService,
    KnowledgeService knowledge,
    UsageLogger usageLogger) : ControllerBase
{
    private static readonly JsonSerializerOptions EventJson = new(JsonSerializerDefaults.Web);

    [HttpGet("sessions")]
    public async Task<IActionResult> Sessions(CancellationToken ct)
    {
        var sessions = await db.ChatSessions.AsNoTracking()
            .OrderByDescending(s => s.UpdatedAt)
            .Select(s => new
            {
                s.Id,
                s.Title,
                s.IsArchived,
                s.UseKnowledge,
                s.CreatedAt,
                s.UpdatedAt,
                ModelSlug = s.Model != null ? s.Model.Slug : null,
                MessageCount = s.Messages.Count
            })
            .ToListAsync(ct);

        return Ok(sessions);
    }

    [HttpGet("sessions/{id:guid}")]
    public async Task<IActionResult> Session(Guid id, CancellationToken ct)
    {
        var session = await db.ChatSessions.AsNoTracking()
            .Where(s => s.Id == id)
            .Select(s => new
            {
                s.Id,
                s.Title,
                s.UseKnowledge,
                s.IsArchived,
                s.SystemPrompt,
                s.CreatedAt,
                s.UpdatedAt,
                ModelSlug = s.Model != null ? s.Model.Slug : null
            })
            .FirstOrDefaultAsync(ct);

        if (session is null)
            return NotFound(new { message = "Session not found." });

        var messages = await db.ChatMessages.AsNoTracking()
            .Where(m => m.SessionId == id)
            .OrderBy(m => m.CreatedAt)
            .Select(m => new
            {
                m.Id,
                role = m.Role.ToString().ToLowerInvariant(),
                m.Content,
                m.ReasoningContent,
                m.PromptTokens,
                m.CompletionTokens,
                m.CreatedAt
            })
            .ToListAsync(ct);

        return Ok(new { session, messages });
    }

    [HttpPost("sessions")]
    public async Task<IActionResult> CreateSession([FromBody] CreateSessionRequest request, CancellationToken ct)
    {
        Guid? userId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var parsed) ? parsed : null;

        var session = new ChatSession
        {
            UserId = userId,
            ModelId = request.ModelId,
            Title = string.IsNullOrWhiteSpace(request.Title) ? "New chat" : request.Title.Trim()
        };

        db.ChatSessions.Add(session);
        await db.SaveChangesAsync(ct);
        return Ok(new { session.Id, session.Title, session.CreatedAt });
    }

    [HttpPatch("sessions/{id:guid}")]
    public async Task<IActionResult> UpdateSession(Guid id, [FromBody] UpdateSessionRequest request, CancellationToken ct)
    {
        var session = await db.ChatSessions.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (session is null)
            return NotFound(new { message = "Session not found." });

        if (request.Title is not null)
            session.Title = request.Title.Trim();

        if (request.UseKnowledge is not null)
            session.UseKnowledge = request.UseKnowledge.Value;

        if (request.IsArchived is not null)
            session.IsArchived = request.IsArchived.Value;

        session.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(new { session.Id, session.Title, session.UseKnowledge, session.IsArchived });
    }

    [HttpDelete("sessions/{id:guid}")]
    public async Task<IActionResult> DeleteSession(Guid id, CancellationToken ct)
    {
        var session = await db.ChatSessions.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (session is null)
            return NotFound(new { message = "Session not found." });

        db.ChatSessions.Remove(session);
        await db.SaveChangesAsync(ct);
        return Ok(new { message = "Session deleted." });
    }

    [HttpGet("search")]
    public async Task<IActionResult> Search([FromQuery] string q, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(q))
            return Ok(Array.Empty<object>());

        var term = q.Trim().ToLowerInvariant();
        var results = await db.ChatMessages.AsNoTracking()
            .Where(m => m.Content.ToLower().Contains(term))
            .OrderByDescending(m => m.CreatedAt)
            .Take(30)
            .Select(m => new
            {
                m.SessionId,
                SessionTitle = m.Session!.Title,
                m.Id,
                role = m.Role.ToString().ToLowerInvariant(),
                Snippet = m.Content.Length > 200 ? m.Content.Substring(0, 200) : m.Content,
                m.CreatedAt
            })
            .ToListAsync(ct);

        return Ok(results);
    }

    [HttpPost("sessions/{id:guid}/messages")]
    public async Task<IActionResult> SendMessage(Guid id, [FromBody] SendMessageRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Content))
            return BadRequest(new { message = "Message is empty." });

        var session = await db.ChatSessions.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (session is null)
            return NotFound(new { message = "Session not found." });

        var status = manager.Status;
        if (!status.Running || status.ModelSlug is null)
            return Conflict(new { message = "No model is loaded. Open Models and load one first." });

        try
        {
            // The process is "running" before llama.cpp has loaded the weights. Wait it out
            // instead of forwarding a request that would fail with 503 "Loading model".
            await manager.WaitUntilReadyAsync(ct);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }

        status = manager.Status;
        if (!status.Running || status.ModelSlug is null)
            return Conflict(new { message = "No model is loaded. Open Models and load one first." });

        var settings = await settingsService.GetAsync(ct);
        var history = await db.ChatMessages.AsNoTracking()
            .Where(m => m.SessionId == id && m.Role != MessageRole.System)
            .OrderBy(m => m.CreatedAt)
            .ToListAsync(ct);

        var userMessage = new ChatMessage
        {
            SessionId = id,
            Role = MessageRole.User,
            Content = request.Content.Trim()
        };

        db.ChatMessages.Add(userMessage);
        session.UpdatedAt = DateTimeOffset.UtcNow;

        if (session.Title == "New chat")
            session.Title = userMessage.Content.Length > 60 ? userMessage.Content[..60] : userMessage.Content;

        await db.SaveChangesAsync(ct);

        var turns = new List<ChatTurn>();
        var systemPrompt = session.SystemPrompt ?? settings.SystemPrompt;

        if (session.UseKnowledge)
        {
            var context = await knowledge.RetrieveAsync(userMessage.Content, ct);
            if (!string.IsNullOrEmpty(context))
                systemPrompt += "\n\nUse the following reference material when it is relevant:\n" + context;
        }

        turns.Add(new ChatTurn("system", systemPrompt));
        foreach (var message in history.TakeLast(20))
            turns.Add(new ChatTurn(message.Role.ToString().ToLowerInvariant(), message.Content));
        turns.Add(new ChatTurn("user", userMessage.Content));
        turns = NormalizeTurns(turns);

        var completionRequest = new CompletionRequest
        {
            Model = status.ModelSlug,
            Messages = turns,
            Temperature = settings.Temperature,
            MaxTokens = settings.MaxTokens,
            EnableThinking = settings.EnableThinking
        };

        Response.Headers.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache";
        Response.Headers["X-Accel-Buffering"] = "no";
        HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();

        var text = new StringBuilder();
        var reasoning = new StringBuilder();
        int? promptTokens = null;
        int? completionTokens = null;
        string? error = null;

        var stopwatch = Stopwatch.StartNew();
        try
        {
            await foreach (var delta in llama.StreamAsync(completionRequest, ct))
            {
                if (delta.Reasoning is not null)
                {
                    reasoning.Append(delta.Reasoning);
                    await WriteEventAsync("reasoning", delta.Reasoning, ct);
                }

                if (delta.Text is not null)
                {
                    text.Append(delta.Text);
                    await WriteEventAsync("delta", delta.Text, ct);
                }

                promptTokens ??= delta.PromptTokens;
                completionTokens ??= delta.CompletionTokens;
            }
        }
        catch (OperationCanceledException)
        {
            // Client disconnected; keep whatever was generated.
        }
        catch (LlamaException ex)
        {
            error = ex.Message;
        }
        catch (HttpRequestException ex)
        {
            error = "Inference server is unreachable: " + ex.Message;
        }

        stopwatch.Stop();

        var assistant = new ChatMessage
        {
            SessionId = id,
            Role = MessageRole.Assistant,
            Content = text.ToString(),
            ReasoningContent = reasoning.Length > 0 ? reasoning.ToString() : null,
            PromptTokens = promptTokens ?? EstimateTokens(string.Concat(turns.Select(t => t.Content))),
            CompletionTokens = completionTokens ?? EstimateTokens(text.ToString())
        };

        if (assistant.Content.Length > 0 || assistant.ReasoningContent is not null)
        {
            // Persist even when the client went away, so the history stays intact.
            db.ChatMessages.Add(assistant);
            session.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(CancellationToken.None);
        }

        await usageLogger.RecordAsync(
            "/api/chat",
            error is null ? 200 : 502,
            assistant.PromptTokens ?? 0,
            assistant.CompletionTokens ?? 0,
            (int)stopwatch.ElapsedMilliseconds,
            userId: session.UserId,
            modelId: session.ModelId,
            ct: CancellationToken.None);

        if (error is not null)
        {
            await WriteEventAsync("error", error, CancellationToken.None);
        }
        else
        {
            await WriteEventAsync("done", new
            {
                messageId = assistant.Id,
                promptTokens = assistant.PromptTokens,
                completionTokens = assistant.CompletionTokens,
                durationMs = stopwatch.ElapsedMilliseconds
            }, CancellationToken.None);
        }

        return new EmptyResult();
    }

    private async Task WriteEventAsync(string type, string payload, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(new { type, text = payload }, EventJson);
        await Response.WriteAsync($"data: {json}\n\n", ct);
        await Response.Body.FlushAsync(ct);
    }

    private async Task WriteEventAsync(string type, object payload, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(new { type, payload }, EventJson);
        await Response.WriteAsync($"data: {json}\n\n", ct);
        await Response.Body.FlushAsync(ct);
    }

    /// <summary>
    /// Some chat templates (Gemma 3 in particular) require strictly alternating roles.
    /// Failed requests leave unanswered user turns behind, so drop stale prompts and
    /// merge any other consecutive same-role messages before calling the model.
    /// </summary>
    private static List<ChatTurn> NormalizeTurns(List<ChatTurn> turns)
    {
        var normalized = new List<ChatTurn>();
        foreach (var turn in turns)
        {
            if (normalized.Count > 0 && normalized[^1].Role == turn.Role)
            {
                normalized[^1] = turn.Role == "user"
                    ? turn // keep only the latest unanswered prompt
                    : new ChatTurn(turn.Role, normalized[^1].Content + "\n\n" + turn.Content);
            }
            else
            {
                normalized.Add(turn);
            }
        }

        return normalized;
    }

    private static int EstimateTokens(string value) => Math.Max(1, value.Length / 4);
}
