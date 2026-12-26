using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RudraAI.Api.Data;
using RudraAI.Api.Entities;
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

/// <param name="Recommended">The one that was asked for, or the best choice for this computer.</param>
public sealed record HubFileDto(string File, string Name, string? Quantization, long SizeBytes, bool Recommended, bool Installed);

public sealed record DownloadModelRequest(string? Repo, string? File, bool Load = true);

[ApiController]
[Route("api/models")]
[Authorize]
public class ModelsController(
    RudraDbContext db,
    ModelRegistryService registry,
    LlamaServerManager manager,
    HuggingFaceHub hub,
    ModelDownloader downloader,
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

    /// <summary>
    /// Finds models on Hugging Face. A name or address of one model gives its files; when that model
    /// has no GGUF files, or for other words, it gives the repositories that have them.
    /// </summary>
    [HttpGet("hub")]
    [Authorize(Roles = nameof(UserRole.Admin))]
    public async Task<IActionResult> Hub([FromQuery] string? q, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(q) || q.Length > 300)
            return BadRequest(new { message = "Enter a model name, for example Qwen/Qwen3.5-4B." });

        var query = HubQuery.Parse(q);
        try
        {
            if (query.Repo is { } repo)
            {
                var files = await hub.FilesAsync(repo, ct);
                if (files is { Count: > 0 })
                    return Ok(new { repo, files = await DescribeAsync(files, query, ct), repos = Array.Empty<HubRepo>() });

                var versions = files is null ? [] : await hub.GgufVersionsAsync(repo, ct);
                if (versions.Count > 0)
                    return Ok(new { repo, files = Array.Empty<object>(), repos = versions });
            }

            return Ok(new { repo = (string?)null, files = Array.Empty<object>(), repos = await hub.SearchAsync(query.Words, ct) });
        }
        catch (HubException ex)
        {
            return StatusCode(502, new { message = ex.Message });
        }
    }

    [HttpGet("download")]
    public IActionResult Download() => Ok(new { download = downloader.Status });

    [HttpPost("download")]
    [Authorize(Roles = nameof(UserRole.Admin))]
    public async Task<IActionResult> StartDownload([FromBody] DownloadModelRequest request, CancellationToken ct)
    {
        try
        {
            return Ok(new { download = await downloader.StartAsync(request.Repo ?? "", request.File ?? "", request.Load, ct) });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (HubException ex)
        {
            return StatusCode(502, new { message = ex.Message });
        }
    }

    [HttpDelete("download")]
    [Authorize(Roles = nameof(UserRole.Admin))]
    public async Task<IActionResult> CancelDownload()
    {
        await downloader.CancelAsync();
        return Ok(new { download = downloader.Status });
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = nameof(UserRole.Admin))]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var model = await db.Models.FirstOrDefaultAsync(m => m.Id == id, ct);
        if (model is null)
            return NotFound(new { message = "Model not found." });
        if (manager.Status is { Running: true } status && status.ModelId == id)
            return BadRequest(new { message = "This model is in use. Choose another model first." });

        try
        {
            await registry.DeleteAsync(model);
            return Ok(new { message = $"Deleted {model.DisplayName}." });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    private async Task<IReadOnlyList<HubFileDto>> DescribeAsync(IReadOnlyList<HubModelFile> files, HubQuery query, CancellationToken ct)
    {
        var known = await db.Models.AsNoTracking().Where(m => m.IsEnabled).Select(m => new { m.FilePath, m.SizeBytes }).ToListAsync(ct);
        var asked = files.FirstOrDefault(f => f.Name == query.File)
                    ?? files.FirstOrDefault(f => string.Equals(f.Quantization, query.Quantization, StringComparison.OrdinalIgnoreCase));
        var best = asked ?? HuggingFaceHub.Recommend(files, (long)(SystemMetricsReader.Read().TotalMemoryMb * 1024 * 1024));

        return files.Select(f => new HubFileDto(
            f.Name,
            Path.GetFileNameWithoutExtension(f.Name),
            f.Quantization,
            f.SizeBytes,
            Recommended: f == best,
            Installed: known.Any(m => m.SizeBytes == f.SizeBytes && m.FilePath.Split('/', '\\')[^1] == f.Name.Split('/')[^1]))).ToList();
    }

    private static ModelDto ToDto(ModelRecord m, bool loaded) =>
        new(m.Id, m.Slug, m.DisplayName, m.Quantization, m.SizeBytes, m.ContextLength, m.IsEnabled, loaded, m.LastLoadedAt);
}
