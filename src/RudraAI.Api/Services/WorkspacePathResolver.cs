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
    /// <summary>Backups, trash and temporary files start with this name and are always protected.</summary>
    internal const string InternalName = ".rudra";

    private const int MaxPathLength = 400;

    private readonly WorkspaceOptions _options;

    public WorkspacePathResolver(IOptions<WorkspaceOptions> options, ILogger<WorkspacePathResolver> logger)
    {
        _options = options.Value;
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_options.Root));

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

        // Strip wrapping quotes/backticks the model likes to add.
        var path = value.Trim().Trim('`', '"', '\'').Trim().Replace('\\', '/');

        while (path.StartsWith("./", StringComparison.Ordinal))
            path = path[2..];

        if (path is "" or ".")
            return string.Empty;

        if (path.StartsWith('/') || DriveLetter().IsMatch(path))
            throw new WorkspaceException(400, "Absolute paths are not allowed. Use a relative path such as src/app.js.");

        // The colon also blocks hidden NTFS streams (file.txt:name). The others cannot be used in a Windows file name.
        if (path.IndexOfAny([':', '<', '>', '"', '|', '?', '*']) >= 0 || path.Any(char.IsControl))
            throw new WorkspaceException(400, "The path contains a character that is not allowed.");

        // The change log stores paths in 500 characters, and a backup path adds a prefix.
        if (path.Length > MaxPathLength)
            throw new WorkspaceException(400, "The path is too long.");

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            if (segment is "." or "..")
                throw new WorkspaceException(400, "Path traversal is not allowed.");

            // Windows drops these, so ".git." would open ".git".
            if (segment.EndsWith(' ') || segment.EndsWith('.'))
                throw new WorkspaceException(400, $"\"{segment}\" ends with a dot or a space, which is not allowed.");

            // The workspace is usually a Windows folder, also when the API runs in a Linux container.
            if (ReservedName().IsMatch(segment))
                throw new WorkspaceException(400, $"\"{segment}\" is a reserved name on Windows. Use another name.");

            // "GIT~1" is a second name for ".git" on Windows and would get past the protected list.
            if (ShortName().IsMatch(segment))
                throw new WorkspaceException(400, $"\"{segment}\" is a short Windows name. Use the full name.");
        }

        if (segments.FirstOrDefault(IsDeniedName) is { } denied)
            throw new WorkspaceException(403,
                $"\"{denied}\" is protected (version control, dependencies, build output or secrets). Use a different path.");

        return string.Join('/', segments);
    }

    /// <summary>Normalize then map to an absolute path, verifying containment and no symlinks.</summary>
    public string Resolve(string? value, bool allowRoot = true)
    {
        var relative = Normalize(value);
        if (relative.Length == 0 && !allowRoot)
            throw new WorkspaceException(400, "A file path is required.");

        return Locate(relative);
    }

    /// <summary>Resolve a path that may not exist yet. Every part that does exist is checked, the file itself included.</summary>
    public string ResolveForWrite(string? value) => Resolve(value, allowRoot: false);

    /// <summary>Absolute path of a backup. Only the file service asks for one; <see cref="Normalize"/> refuses them.</summary>
    internal string ResolveBackup(string relative)
    {
        if (!relative.StartsWith(InternalName + "/", StringComparison.Ordinal))
            throw new WorkspaceException(409, "The backup for this change is missing.");

        return Locate(relative);
    }

    public string ToRelative(string absolute)
    {
        var relative = Path.GetRelativePath(Root, absolute).Replace('\\', '/');
        return relative == "." ? string.Empty : relative;
    }

    public bool IsDenied(string relativePath)
        => relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Any(IsDeniedName);

    /// <summary>True when a file or folder with this name is protected, wherever it is.</summary>
    internal bool IsDeniedName(string name)
        => name.StartsWith(InternalName, StringComparison.OrdinalIgnoreCase)
           || _options.DeniedSegments.Contains(name, StringComparer.OrdinalIgnoreCase)
           || _options.DeniedFilePatterns.Any(pattern => FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: true));

    /// <summary>Status and message for a file system error, without the server's own folder names.</summary>
    internal (int StatusCode, string Message) Describe(Exception ex) => ex switch
    {
        WorkspaceException workspace => (workspace.StatusCode, workspace.Message),
        FileNotFoundException or DirectoryNotFoundException => (404, "The file or folder no longer exists."),
        UnauthorizedAccessException => (403, "The system refused access to this file or folder."),
        _ => (500, ex.Message
            .Replace(Root + Path.DirectorySeparatorChar, string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace(Root, "the workspace", StringComparison.OrdinalIgnoreCase))
    };

    private string Locate(string relative)
    {
        if (!Directory.Exists(Root))
            throw new WorkspaceException(503, "The workspace folder is not mounted. Check WORKSPACE_HOST_PATH and restart.");

        var absolute = Path.GetFullPath(Path.Combine(Root, relative));
        var inside = Path.GetRelativePath(Root, absolute);
        if (inside == ".")
            return Root;
        if (inside == ".." || inside.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) || Path.IsPathRooted(inside))
            throw new WorkspaceException(400, "Path is outside the workspace root.");

        var segments = inside.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        var current = Root;
        for (var i = 0; i < segments.Length; i++)
        {
            current = Path.Combine(current, segments[i]);

            FileAttributes attributes;
            try
            {
                // Looks at the link itself, so a link to a missing target is found too.
                attributes = File.GetAttributes(current);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                break;
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new WorkspaceException(403, "Symbolic links are not supported.");
            if (i < segments.Length - 1 && (attributes & FileAttributes.Directory) == 0)
                throw new WorkspaceException(400, $"\"{segments[i]}\" is a file, not a folder.");
        }

        return absolute;
    }

    [GeneratedRegex(@"^[A-Za-z]:")]
    private static partial Regex DriveLetter();

    [GeneratedRegex(@"^(con|prn|aux|nul|conin\$|conout\$|(com|lpt)[0-9¹²³])\s*(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReservedName();

    [GeneratedRegex(@"^[^.]{1,7}~\d{1,6}(\.[^.]{0,3})?$")]
    private static partial Regex ShortName();
}
