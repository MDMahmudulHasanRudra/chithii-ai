namespace RudraAI.Api.Services;

public sealed record WorkspaceRootInfo(
    string Root,
    string DisplayRoot,
    bool Exists,
    bool Writable,
    long MaxFileBytes,
    int MaxReadChars,
    int RequiredContextSize);

public sealed record WorkspaceEntry(
    string Name,
    string Path,
    bool IsDirectory,
    long Bytes,
    DateTimeOffset ModifiedAt);

public sealed record WorkspaceFileContent(
    string Path,
    string Content,
    string Hash,
    long Bytes,
    DateTimeOffset ModifiedAt,
    bool Truncated);

public sealed record WorkspaceChangeInfo(
    Guid Id,
    string Path,
    string? PreviousPath,
    string Kind,
    long Bytes,
    DateTimeOffset CreatedAt,
    bool IsUndone,
    string? AfterHash);

public sealed record WorkspaceSearchHit(string Path, int Line, string Preview);
