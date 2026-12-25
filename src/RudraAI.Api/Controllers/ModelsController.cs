using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RudraAI.Api.Data;
using RudraAI.Api.Services;

namespace RudraAI.Api.Controllers;

public sealed record ModelDto(
    Guid Id,
    string Slug,
    string DisplayName,
    string? Quantization,
    long SizeBytes,
    int ContextLength,
    bool IsEnabled,
    bool Loaded,
    DateTimeOffset? LastLoadedAt);

[ApiController]
[Route("api/models")]
[Authorize]
public class ModelsController(
    RudraDbContext db,
    ModelRegistryService registry,
    LlamaServerManager manager,
    IHostApplicationLifetime lifetime) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var models = await db.Models.AsNoTracking().OrderBy(m => m.DisplayName).ToListAsync(ct);
        var status = manager.Status;
        return Ok(models.Select(m => ToDto(m, status.ModelId == m.Id)));
    }

    [HttpPost("scan")]
    public async Task<IActionResult> Scan(CancellationToken ct)
    {
        await registry.ScanAsync(ct);
        return await List(ct);
    }

    [HttpPost("{id:guid}/load")]
    public async Task<IActionResult> Load(Guid id, CancellationToken ct)
    {
        var model = await db.Models.FirstOrDefaultAsync(m => m.Id == id, ct);
        if (model is null)
            return NotFound(new { message = "Model not found." });

        try
        {
            // Not tied to the request: a load goes on when the browser leaves the page.
            var status = await manager.LoadAsync(model, lifetime.ApplicationStopping);
            model.LastLoadedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(CancellationToken.None);
            return Ok(new { message = $"Loaded {model.DisplayName}.", status });
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or FileNotFoundException)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested)
        {
            return StatusCode(503, new { message = "The server is shutting down." });
        }
    }

    [HttpPost("unload")]
    public async Task<IActionResult> Unload()
    {
        var status = await manager.UnloadAsync();
        return Ok(new { message = "Inference stopped.", status });
    }

    [HttpGet("status")]
    public IActionResult Status() => Ok(new { status = manager.Status, log = manager.RecentLog() });

    [HttpPost("import")]
    [RequestSizeLimit(8L * 1024 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 8L * 1024 * 1024 * 1024)]
    public async Task<IActionResult> Import(IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { message = "No file uploaded." });

        try
        {
            await using var stream = file.OpenReadStream();
            var model = await registry.ImportAsync(stream, file.FileName, ct);
            return Ok(new { message = $"Imported {model.DisplayName}.", model = ToDto(model, false) });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    private static ModelDto ToDto(Entities.ModelRecord m, bool loaded) =>
        new(m.Id, m.Slug, m.DisplayName, m.Quantization, m.SizeBytes, m.ContextLength, m.IsEnabled, loaded, m.LastLoadedAt);
}
