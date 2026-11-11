using Microsoft.EntityFrameworkCore;
using RudraAI.Api.Data;
using RudraAI.Api.Entities;

namespace RudraAI.Api.Services;

/// <summary>
/// Document storage plus keyword retrieval. Real vector RAG needs an embedding
/// model; until one is provisioned this ranks chunks by term overlap.
/// </summary>
public sealed class KnowledgeService(RudraDbContext db)
{
    private const int ChunkSize = 800;

    public async Task<KnowledgeDocument> AddAsync(string title, string fileName, string content, CancellationToken ct)
    {
        var chunks = Chunk(content);
        var document = new KnowledgeDocument
        {
            Title = string.IsNullOrWhiteSpace(title) ? fileName : title.Trim(),
            FileName = fileName,
            SizeBytes = System.Text.Encoding.UTF8.GetByteCount(content),
            ChunkCount = chunks.Count
        };

        for (var i = 0; i < chunks.Count; i++)
            document.Chunks.Add(new KnowledgeChunk { Ordinal = i, Content = chunks[i] });

        db.KnowledgeDocuments.Add(document);
        await db.SaveChangesAsync(ct);
        return document;
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct)
    {
        var document = await db.KnowledgeDocuments.FirstOrDefaultAsync(d => d.Id == id, ct);
        if (document is null)
            return false;

        db.KnowledgeDocuments.Remove(document);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<string?> RetrieveAsync(string query, CancellationToken ct, int top = 3)
    {
        var terms = query.ToLowerInvariant()
            .Split([' ', ',', '.', '?', '!', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length >= 3)
            .Distinct()
            .Take(12)
            .ToArray();

        if (terms.Length == 0)
            return null;

        var chunks = await db.KnowledgeChunks.AsNoTracking()
            .Select(c => new { c.Content, c.DocumentId })
            .Take(2000)
            .ToListAsync(ct);

        if (chunks.Count == 0)
            return null;

        var titles = await db.KnowledgeDocuments.AsNoTracking()
            .ToDictionaryAsync(d => d.Id, d => d.Title, cancellationToken: ct);

        var hits = chunks
            .Select(c =>
            {
                var lower = c.Content.ToLowerInvariant();
                var score = terms.Count(t => lower.Contains(t, StringComparison.Ordinal));
                return (c, score);
            })
            .Where(x => x.score > 0)
            .OrderByDescending(x => x.score)
            .Take(top)
            .Select(x => $"[{titles.GetValueOrDefault(x.c.DocumentId, "document")}] {x.c.Content}")
            .ToList();

        return hits.Count == 0 ? null : string.Join("\n\n---\n\n", hits);
    }

    private static List<string> Chunk(string content)
    {
        var chunks = new List<string>();
        var paragraphs = content.Split(["\r\n\r\n", "\n\n"], StringSplitOptions.RemoveEmptyEntries);
        var buffer = new System.Text.StringBuilder();

        foreach (var paragraph in paragraphs)
        {
            var text = paragraph.Trim();
            if (text.Length == 0)
                continue;

            while (text.Length > ChunkSize)
            {
                if (buffer.Length > 0)
                {
                    chunks.Add(buffer.ToString().Trim());
                    buffer.Clear();
                }

                chunks.Add(text[..ChunkSize]);
                text = text[ChunkSize..];
            }

            if (buffer.Length + text.Length + 2 > ChunkSize && buffer.Length > 0)
            {
                chunks.Add(buffer.ToString().Trim());
                buffer.Clear();
            }

            buffer.AppendLine(text);
        }

        if (buffer.Length > 0)
            chunks.Add(buffer.ToString().Trim());

        return chunks.Count == 0 ? [content] : chunks;
    }
}
