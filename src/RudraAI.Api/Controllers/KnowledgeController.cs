using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RudraAI.Api.Data;
using RudraAI.Api.Services;

namespace RudraAI.Api.Controllers;

[ApiController]
[Route("api/knowledge")]
[Authorize]
public class KnowledgeController(RudraDbContext db, KnowledgeService knowledge) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var documents = await db.KnowledgeDocuments.AsNoTracking()
            .OrderByDescending(d => d.CreatedAt)
            .Select(d => new { d.Id, d.Title, d.FileName, d.SizeBytes, d.ChunkCount, d.CreatedAt })
            .ToListAsync(ct);

        return Ok(documents);
    }

    [HttpPost("upload")]
    [RequestSizeLimit(32 * 1024 * 1024)]
    public async Task<IActionResult> Upload(IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { message = "No file uploaded." });

        if (file.Length > 8 * 1024 * 1024)
            return BadRequest(new { message = "File is larger than 8 MB." });

        using var reader = new StreamReader(file.OpenReadStream());
        var content = await reader.ReadToEndAsync(ct);

        if (string.IsNullOrWhiteSpace(content))
            return BadRequest(new { message = "File is empty or not plain text." });

        if (!IsPlainText(content))
            return BadRequest(new { message = "This is not a plain text file. Upload a text or Markdown file." });

        var document = await knowledge.AddAsync(Path.GetFileNameWithoutExtension(file.FileName), file.FileName, content, ct);
        return Ok(new { document.Id, document.Title, document.ChunkCount });
    }

    [HttpPost("text")]
    public async Task<IActionResult> AddText([FromBody] AddTextRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Content))
            return BadRequest(new { message = "Content is required." });

        if (!IsPlainText(request.Content))
            return BadRequest(new { message = "The content is not plain text." });

        var document = await knowledge.AddAsync(
            string.IsNullOrWhiteSpace(request.Title) ? "Pasted note" : request.Title,
            "pasted.txt",
            request.Content,
            ct);

        return Ok(new { document.Id, document.Title, document.ChunkCount });
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var deleted = await knowledge.DeleteAsync(id, ct);
        return deleted ? Ok(new { message = "Deleted." }) : NotFound(new { message = "Document not found." });
    }

    /// <summary>Text never holds a NUL character; PDF, Word and image files do. PostgreSQL cannot store it either.</summary>
    internal static bool IsPlainText(string content) => !content.Contains('\0');
}

public sealed record AddTextRequest(string? Title, string Content);
