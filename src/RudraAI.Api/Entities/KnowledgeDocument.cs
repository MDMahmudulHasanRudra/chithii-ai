namespace RudraAI.Api.Entities;

/// <summary>
/// Uploaded reference material. Retrieval is keyword based for now: an embedding
/// model would be required for true vector RAG, and none is provisioned yet.
/// </summary>
public class KnowledgeDocument
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public int ChunkCount { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public ICollection<KnowledgeChunk> Chunks { get; set; } = [];
}

public class KnowledgeChunk
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DocumentId { get; set; }
    public KnowledgeDocument? Document { get; set; }
    public int Ordinal { get; set; }
    public string Content { get; set; } = string.Empty;
}
