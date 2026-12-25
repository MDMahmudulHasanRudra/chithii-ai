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
    UsageLogger usageLogger,
    ILogger<ChatController> logger) : ControllerBase
{
    private const string DefaultTitle = "New chat";
    private const int MaxTitleLength = 200; // the column limit in RudraDbContext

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

        if (request.ModelId is not null && !await db.Models.AnyAsync(m => m.Id == request.ModelId, ct))
            return BadRequest(new { message = "Model not found." });

        var title = ChatPromptBuilder.CleanName(request.Title, MaxTitleLength);
        var session = new ChatSession
        {
            UserId = userId,
            ModelId = request.ModelId,
            Title = title.Length > 0 ? title : DefaultTitle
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
        {
            var title = ChatPromptBuilder.CleanName(request.Title, MaxTitleLength);
            if (title.Length == 0)
                return BadRequest(new { message = "The title cannot be empty." });

            session.Title = title;
        }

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
        var term = q?.Replace("\0", string.Empty).Trim();
        if (string.IsNullOrEmpty(term))
            return Ok(Array.Empty<object>());

        var pattern = ContainsPattern(term);
        var results = await db.ChatMessages.AsNoTracking()
            .Where(m => EF.Functions.ILike(m.Content, pattern, "\\"))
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

    /// <summary>ILIKE pattern for the text as typed, with \ as the escape character: % and _ are not wildcards here.</summary>
    internal static string ContainsPattern(string term) =>
        "%" + term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    [HttpPost("sessions/{id:guid}/messages")]
    public async Task<IActionResult> SendMessage(Guid id, [FromBody] SendMessageRequest request, CancellationToken ct)
    {
        // PostgreSQL text cannot hold NUL.
        var content = request.Content?.Replace("\0", string.Empty).Trim();
        if (string.IsNullOrEmpty(content))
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
        settings = settings with { ContextSize = status.ContextSize ?? settings.ContextSize };
        var history = await db.ChatMessages.AsNoTracking()
            .Where(m => m.SessionId == id && (m.Role == MessageRole.User || m.Role == MessageRole.Assistant))
            .OrderByDescending(m => m.CreatedAt)
            .Take(ChatPromptBuilder.MostTurnsThatFit(settings.ContextSize))
            .Select(m => new { m.Role, m.Content })
            .ToListAsync(ct);
        history.Reverse();

        var passages = session.UseKnowledge ? await knowledge.RetrieveAsync(content, ct) : [];

        ChatPrompt prompt;
        try
        {
            prompt = ChatPromptBuilder.Build(
                settings,
                session.SystemPrompt ?? settings.SystemPrompt,
                passages,
                history.Select(m => new ChatTurn(m.Role == MessageRole.User ? "user" : "assistant", m.Content)).ToList(),
                content);
        }
        catch (InvalidOperationException ex)
        {
            // Nothing is saved: a question that can never be answered does not belong in the history.
            return BadRequest(new { message = ex.Message });
        }

        db.ChatMessages.Add(new ChatMessage { SessionId = id, Role = MessageRole.User, Content = content });
        session.UpdatedAt = DateTimeOffset.UtcNow;

        if (session.Title == DefaultTitle)
            session.Title = ChatPromptBuilder.CleanName(content, 60);

        await db.SaveChangesAsync(ct);

        var sampling = SamplingDefaults.For(status.ModelSlug, settings.EnableThinking);
        var completionRequest = new CompletionRequest
        {
            Model = status.ModelSlug,
            Messages = prompt.Turns,
            Temperature = settings.Temperature,
            MaxTokens = prompt.MaxTokens,
            TopP = sampling?.TopP,
            TopK = sampling?.TopK,
            MinP = sampling?.MinP,
            EnableThinking = settings.EnableThinking
        };

        // From here on the response has started: every failure must end as an "error" event.
        Response.Headers.ContentType = "text/event-stream";
        // no-transform: a proxy that compresses the stream would hold it back until the end.
        Response.Headers.CacheControl = "no-cache, no-transform";
        Response.Headers["X-Accel-Buffering"] = "no";
        HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();

        var stopwatch = Stopwatch.StartNew();
        var answer = await RelayAnswerAsync(llama, completionRequest, Response, logger, ct);
        stopwatch.Stop();

        var assistant = new ChatMessage
        {
            SessionId = id,
            Role = MessageRole.Assistant,
            Content = answer.Text,
            ReasoningContent = answer.Reasoning.Length > 0 ? answer.Reasoning : null,
            PromptTokens = answer.PromptTokens ?? prompt.Turns.Sum(t => ChatPromptBuilder.EstimateTokens(t.Content)),
            CompletionTokens = answer.CompletionTokens
                ?? ChatPromptBuilder.EstimateTokens(answer.Text) + ChatPromptBuilder.EstimateTokens(answer.Reasoning)
        };

        if (!answer.IsEmpty)
        {
            try
            {
                // Persist even when the client went away, so the history stays intact.
                db.ChatMessages.Add(assistant);
                session.UpdatedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                // For example: the chat was deleted in another tab while the model was answering.
                logger.LogError(ex, "Could not save the chat answer");
                db.ChangeTracker.Clear();
                answer = answer with { Error = answer.Error ?? "The answer could not be saved." };
            }
        }

        try
        {
            await usageLogger.RecordAsync(
                "/api/chat",
                answer.StatusCode,
                assistant.PromptTokens ?? 0,
                assistant.CompletionTokens ?? 0,
                (int)stopwatch.ElapsedMilliseconds,
                userId: session.UserId,
                modelId: status.ModelId,
                ct: CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not record usage");
        }

        await WriteLastEventAsync(Response, answer.Error, new
        {
            messageId = assistant.Id,
            promptTokens = assistant.PromptTokens,
            completionTokens = assistant.CompletionTokens,
            durationMs = stopwatch.ElapsedMilliseconds,
            finishReason = answer.FinishReason,
            trimmed = prompt.Trimmed
        }, ct);

        return new EmptyResult();
    }

    /// <summary>What came back from the model. <see cref="Error"/> is text for the user.</summary>
    internal sealed record ChatAnswer(
        string Text,
        string Reasoning,
        int? PromptTokens,
        int? CompletionTokens,
        string? FinishReason,
        string? Error,
        int StatusCode)
    {
        public bool IsEmpty => Text.Length == 0 && Reasoning.Length == 0;
    }

    /// <summary>Passes the answer on to the client as it is generated. Never throws: a failure is in the result.</summary>
    internal static async Task<ChatAnswer> RelayAnswerAsync(
        LlamaClient llama,
        CompletionRequest completionRequest,
        HttpResponse response,
        ILogger logger,
        CancellationToken ct)
    {
        var text = new StringBuilder();
        var reasoning = new StringBuilder();
        int? promptTokens = null;
        int? completionTokens = null;
        string? finishReason = null;
        string? error = null;
        var statusCode = 200;

        try
        {
            await foreach (var delta in llama.StreamAsync(completionRequest, ct))
            {
                if (delta.Reasoning is not null)
                {
                    reasoning.Append(delta.Reasoning);
                    await WriteEventAsync(response, new { type = "reasoning", text = delta.Reasoning }, ct);
                }

                if (delta.Text is not null)
                {
                    text.Append(delta.Text);
                    await WriteEventAsync(response, new { type = "delta", text = delta.Text }, ct);
                }

                promptTokens = delta.PromptTokens ?? promptTokens;
                completionTokens = delta.CompletionTokens ?? completionTokens;
                finishReason = delta.FinishReason ?? finishReason;
            }

            if (text.Length == 0 && reasoning.Length == 0)
                error = "The model returned an empty answer. Try again.";
            else if (finishReason is null)
                error = "The model stopped before the answer was complete. Try again.";

            if (error is not null)
                statusCode = 502;
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            // Client disconnected; keep whatever was generated.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Chat answer failed");
            error = ChatPromptBuilder.PlainError(ex);
            statusCode = ChatPromptBuilder.IsContextOverflow(ex) ? 400 : 502;
        }

        return new ChatAnswer(
            text.ToString(), reasoning.ToString(), promptTokens, completionTokens, finishReason, error, statusCode);
    }

    /// <summary>Ends the stream with "error" or "done". Writes nothing when the client is gone.</summary>
    internal static async Task WriteLastEventAsync(HttpResponse response, string? error, object done, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
            return;

        try
        {
            if (error is not null)
                await WriteEventAsync(response, new { type = "error", text = error }, ct);
            else
                await WriteEventAsync(response, new { type = "done", payload = done }, ct);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException)
        {
            // The client left at the last moment.
        }
    }

    private static async Task WriteEventAsync(HttpResponse response, object data, CancellationToken ct)
    {
        await response.WriteAsync($"data: {JsonSerializer.Serialize(data, EventJson)}\n\n", ct);
        await response.Body.FlushAsync(ct);
    }
}
