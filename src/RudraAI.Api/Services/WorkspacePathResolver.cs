using System.IO.Enumeration;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using RudraAI.Api.Options;

namespace RudraAI.Api.Services;

/// <summary>Error raised by the workspace layer; carries the HTTP status the API should return.</summary>
public sealed class WorkspaceException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

/// <summary>
/// Resolves every workspace-relative path to an absolute path and guarantees it stays
/// inside the configured root. Rejects traversal, absolute paths, symlinks and secrets.
/// </summary>
public sealed partial class WorkspacePathResolver
{
    private readonly WorkspaceOptions _options;

    public WorkspacePathResolver(IOptions<WorkspaceOptions> options, ILogger<WorkspacePathResolver> logger)
    {
        _options = options.Value;
        Root = Path.GetFullPath(_options.Root);

        try
        {
            Directory.CreateDirectory(Root);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Workspace root {Root} could not be created", Root);
        }

        if (!Directory.Exists(Root))
            logger.LogWarning("Workspace root {Root} does not exist; workspace endpoints will fail until it is mounted", Root);
    }

    public string Root { get; }

    public string DisplayRoot => _options.DisplayRoot;

    public WorkspaceOptions Options => _options;

    /// <summary>Normalize a user/model supplied relative path, or throw.</summary>
    public string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new WorkspaceException(400, "A path is required.");

        var path = value.Trim().Replace('\\', '/');

        // Strip wrapping quotes/backticks the model likes to add.
        path = path.Trim('`', '"', '\'');

        while (path.StartsWith("./", StringComparison.Ordinal))
            path = path[2..];

        if (path is "" or ".")
            return string.Empty;

        if (path.StartsWith('/') || path.StartsWith("//", StringComparison.Ordinal) || DriveLetter().IsMatch(path))
            throw new WorkspaceException(400, "Absolute paths are not allowed.");

        if (path.Contains(':'))
            throw new WorkspaceException(400, "Path contains an invalid character.");

        if (path.Contains('\0'))
            throw new WorkspaceException(400, "Path contains an invalid character.");

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            if (segment is "." or "..")
                throw new WorkspaceException(400, "Path traversal is not allowed.");

            if (segment.EndsWith(' ') || segment.EndsWith('.'))
                throw new WorkspaceException(400, "Path segment ends with an invalid character.");
        }

        var normalized = string.Join('/', segments);
        if (IsDenied(normalized))
            throw new WorkspaceException(403, "That path is protected and cannot be accessed.");

        return normalized;
    }

    /// <summary>Normalize then map to an absolute path, verifying containment and no symlinks.</summary>
    public string Resolve(string? value, bool allowRoot = true)
    {
        var relative = Normalize(value);
        if (relative.Length == 0)
        {
            if (!allowRoot)
                throw new WorkspaceException(400, "A file path is required.");
            return Root;
        }

        var absolute = Path.GetFullPath(Path.Combine(Root, relative));
        AssertInside(absolute);
        RejectSymlinks(absolute);
        return absolute;
    }

    /// <summary>Resolve the parent directory for a path that may not exist yet.</summary>
    public string ResolveForWrite(string? value)
    {
        var relative = Normalize(value);
        if (relative.Length == 0)
            throw new WorkspaceException(400, "A file path is required.");

        var absolute = Path.GetFullPath(Path.Combine(Root, relative));
        AssertInside(absolute);

        var parent = Path.GetDirectoryName(absolute);
        while (parent is not null && parent.Length > Root.Length)
        {
            if (Directory.Exists(parent))
            {
                RejectSymlinks(parent);
                break;
            }
            parent = Path.GetDirectoryName(parent);
        }

        return absolute;
    }

    public string ToRelative(string absolute)
    {
        var relative = Path.GetRelativePath(Root, absolute).Replace('\\', '/');
        return relative == "." ? string.Empty : relative;
    }

    public bool IsDenied(string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath))
            return false;

        var segments = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            if (_options.DeniedSegments.Any(d => string.Equals(d, segment, StringComparison.OrdinalIgnoreCase)))
                return true;
        }

        var name = segments.Length > 0 ? segments[^1] : relativePath;
        return _options.DeniedFilePatterns.Any(pattern =>
            FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: true));
    }

    private void AssertInside(string absolute)
    {
        if (!Directory.Exists(Root))
            throw new WorkspaceException(503, "The workspace folder is not mounted. Check WORKSPACE_HOST_PATH and restart.");

        var relative = Path.GetRelativePath(Root, absolute);
        if (relative == ".." || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            throw new WorkspaceException(400, "Path is outside the workspace root.");
    }

    private void RejectSymlinks(string absolute)
    {
        var relative = Path.GetRelativePath(Root, absolute);
        var current = Root;

        foreach (var segment in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);

            if (!File.Exists(current) && !Directory.Exists(current))
                return;

            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new WorkspaceException(403, "Symbolic links are not supported.");
            }
            catch (FileNotFoundException)
            {
                return;
            }
        }
    }

    [GeneratedRegex(@"^[A-Za-z]:")]
    private static partial Regex DriveLetter();
}
