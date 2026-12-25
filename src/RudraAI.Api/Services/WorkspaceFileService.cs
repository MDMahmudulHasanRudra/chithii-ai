using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RudraAI.Api.Data;
using RudraAI.Api.Entities;
using RudraAI.Api.Options;

namespace RudraAI.Api.Services;

/// <summary>
/// The only component allowed to touch the workspace filesystem. Every mutation is
/// backed up under <c>.rudra</c> and written to the change log so it can be undone.
/// </summary>
public sealed class WorkspaceFileService(
    WorkspacePathResolver paths,
    RudraDbContext db,
    IOptions<WorkspaceOptions> options)
{
    private readonly WorkspaceOptions _options = options.Value;

    public WorkspaceRootInfo GetRootInfo()
    {
        var exists = Directory.Exists(paths.Root);
        var writable = false;

        if (exists)
        {
            try
            {
                var probe = Path.Combine(paths.Root, $".rudra-write-{Guid.NewGuid():N}");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                writable = true;
            }
            catch
            {
                writable = false;
            }
        }

        return new WorkspaceRootInfo(
            paths.Root,
            paths.DisplayRoot,
            exists,
            writable,
            _options.MaxFileBytes,
            _options.MaxReadChars,
            _options.RequiredContextSize);
    }

    public string NormalizeProject(string? value)
    {
        var project = paths.Normalize(value);
        if (project.Length == 0)
            throw new WorkspaceException(400, "Choose a project folder inside the workspace.");
        return project;
    }

    public string ToWorkspacePath(string project, string? actionPath)
    {
        var relative = paths.Normalize(actionPath ?? ".");
        if (relative.Length == 0)
            return project;
        return $"{project}/{relative}";
    }

    public IReadOnlyList<WorkspaceEntry> List(string? workspacePath, bool directoriesOnly = false)
    {
        var absolute = paths.Resolve(workspacePath);
        if (File.Exists(absolute))
            throw new WorkspaceException(400, "That path is a file, not a folder.");
        if (!Directory.Exists(absolute))
            throw new WorkspaceException(404, "Folder not found.");

        var entries = new List<WorkspaceEntry>();
        foreach (var info in new DirectoryInfo(absolute).EnumerateFileSystemInfos())
        {
            var relative = paths.ToRelative(info.FullName);
            if (paths.IsDenied(relative))
                continue;
            if (info.LinkTarget is not null)
                continue;

            var isDirectory = info is DirectoryInfo;
            if (directoriesOnly && !isDirectory)
                continue;

            entries.Add(new WorkspaceEntry(
                info.Name,
                relative,
                isDirectory,
                isDirectory ? 0 : ((FileInfo)info).Length,
                info.LastWriteTimeUtc));
        }

        return entries
            .OrderByDescending(e => e.IsDirectory)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public WorkspaceFileContent Read(string? workspacePath)
    {
        var absolute = paths.Resolve(workspacePath, allowRoot: false);
        if (Directory.Exists(absolute))
            throw new WorkspaceException(400, "That path is a folder.");
        if (!File.Exists(absolute))
            throw new WorkspaceException(404, "File not found.");

        var info = new FileInfo(absolute);
        var maxBytes = Math.Min(_options.MaxFileBytes, (long)_options.MaxReadChars * 4);

        using var stream = new FileStream(absolute, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var length = (int)Math.Min(stream.Length, maxBytes);
        var buffer = new byte[length];
        var read = stream.Read(buffer, 0, length);
        if (read != length)
            Array.Resize(ref buffer, read);

        if (LooksBinary(buffer))
            throw new WorkspaceException(415, "Binary files are not supported.");

        var hash = length == info.Length ? Sha256(buffer) : Sha256File(absolute);
        var content = Encoding.UTF8.GetString(buffer);
        var truncated = info.Length > buffer.Length || content.Length > _options.MaxReadChars;
        if (content.Length > _options.MaxReadChars)
            content = content[.._options.MaxReadChars];

        return new WorkspaceFileContent(
            paths.ToRelative(absolute),
            content,
            hash,
            info.Length,
            info.LastWriteTimeUtc,
            truncated);
    }

    public async Task<WorkspaceChangeInfo> WriteAsync(
        string? workspacePath,
        string content,
        string? expectedHash,
        string projectPath,
        Guid? userId,
        Guid? runId,
        bool manual,
        CancellationToken ct)
    {
        var absolute = paths.ResolveForWrite(workspacePath);
        if (Directory.Exists(absolute))
            throw new WorkspaceException(400, "That path is a folder.");

        var bytes = Encoding.UTF8.GetByteCount(content);
        if (bytes > _options.MaxFileBytes)
            throw new WorkspaceException(413, $"File is too large ({bytes} bytes). Limit is {_options.MaxFileBytes} bytes.");

        var existed = File.Exists(absolute);
        if (expectedHash is not null)
        {
            if (!existed)
                throw new WorkspaceException(409, "The file no longer exists on disk.");
            var current = Sha256File(absolute);
            if (!string.Equals(current, expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new WorkspaceException(409, "The file changed on disk since it was opened. Reload it before saving.");
        }

        var changeId = Guid.NewGuid();
        var relative = paths.ToRelative(absolute);
        var backup = existed ? BackupExisting(absolute, changeId, relative) : null;
        var beforeHash = existed ? Sha256File(absolute) : null;

        Directory.CreateDirectory(Path.GetDirectoryName(absolute)!);
        var temp = Path.Combine(Path.GetDirectoryName(absolute)!, $".rudra-{Guid.NewGuid():N}.tmp");
        await File.WriteAllTextAsync(temp, content, new UTF8Encoding(false), ct);
        File.Move(temp, absolute, overwrite: true);

        var change = new WorkspaceChange
        {
            Id = changeId,
            UserId = userId,
            RunId = runId,
            ProjectPath = projectPath,
            Path = relative,
            Kind = manual
                ? (existed ? WorkspaceChangeKind.ManualUpdate : WorkspaceChangeKind.Create)
                : (existed ? WorkspaceChangeKind.Update : WorkspaceChangeKind.Create),
            BackupPath = backup,
            BeforeHash = beforeHash,
            AfterHash = Sha256File(absolute),
            Bytes = bytes
        };

        db.WorkspaceChanges.Add(change);
        await db.SaveChangesAsync(ct);
        return ToInfo(change);
    }

    public async Task<WorkspaceChangeInfo> AppendAsync(
        string? workspacePath,
        string content,
        string projectPath,
        Guid? userId,
        Guid? runId,
        CancellationToken ct)
    {
        var existing = string.Empty;
        try
        {
            existing = Read(workspacePath).Content;
        }
        catch (WorkspaceException ex) when (ex.StatusCode == 404)
        {
        }

        return await WriteAsync(workspacePath, existing + content, null, projectPath, userId, runId, manual: false, ct);
    }

    public async Task<WorkspaceChangeInfo> DeleteAsync(
        string? workspacePath,
        string? expectedHash,
        string projectPath,
        Guid? userId,
        Guid? runId,
        CancellationToken ct)
    {
        var absolute = paths.Resolve(workspacePath, allowRoot: false);
        if (!File.Exists(absolute))
            throw new WorkspaceException(404, "File not found.");

        if (expectedHash is not null)
        {
            var current = Sha256File(absolute);
            if (!string.Equals(current, expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new WorkspaceException(409, "The file changed on disk since it was opened.");
        }

        var changeId = Guid.NewGuid();
        var relative = paths.ToRelative(absolute);
        var trash = TrashPath(changeId, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(trash)!);
        File.Move(absolute, trash);

        var change = new WorkspaceChange
        {
            Id = changeId,
            UserId = userId,
            RunId = runId,
            ProjectPath = projectPath,
            Path = relative,
            Kind = WorkspaceChangeKind.Delete,
            BackupPath = paths.ToRelative(trash),
            BeforeHash = expectedHash,
            Bytes = 0
        };

        db.WorkspaceChanges.Add(change);
        await db.SaveChangesAsync(ct);
        return ToInfo(change);
    }

    public async Task<WorkspaceChangeInfo> MoveAsync(
        string? fromPath,
        string? toPath,
        string projectPath,
        Guid? userId,
        Guid? runId,
        CancellationToken ct)
    {
        var from = paths.Resolve(fromPath, allowRoot: false);
        var to = paths.ResolveForWrite(toPath);

        if (!File.Exists(from) && !Directory.Exists(from))
            throw new WorkspaceException(404, "Source not found.");
        if (File.Exists(to) || Directory.Exists(to))
            throw new WorkspaceException(409, "The destination already exists.");

        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        if (Directory.Exists(from))
            Directory.Move(from, to);
        else
            File.Move(from, to);

        var change = new WorkspaceChange
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            RunId = runId,
            ProjectPath = projectPath,
            Path = paths.ToRelative(to),
            PreviousPath = paths.ToRelative(from),
            Kind = WorkspaceChangeKind.Rename,
            Bytes = 0
        };

        db.WorkspaceChanges.Add(change);
        await db.SaveChangesAsync(ct);
        return ToInfo(change);
    }

    public void CreateDirectory(string? workspacePath)
    {
        var absolute = paths.Resolve(workspacePath);
        if (File.Exists(absolute))
            throw new WorkspaceException(409, "A file already exists at that path.");
        Directory.CreateDirectory(absolute);
    }

    public IReadOnlyList<WorkspaceSearchHit> Search(string projectPath, string query, string? scopePath = null)
    {
        if (string.IsNullOrWhiteSpace(query))
            return [];

        var scope = string.IsNullOrWhiteSpace(scopePath) ? projectPath : $"{projectPath}/{paths.Normalize(scopePath)}";
        var absolute = paths.Resolve(scope);
        if (!Directory.Exists(absolute))
            return [];

        var hits = new List<WorkspaceSearchHit>();
        var scanned = 0;

        foreach (var file in Directory.EnumerateFiles(absolute, "*", new EnumerationOptions
                 {
                     RecurseSubdirectories = true,
                     IgnoreInaccessible = true,
                     AttributesToSkip = FileAttributes.ReparsePoint
                 }))
        {
            if (hits.Count >= 100 || scanned++ >= 2_000)
                break;

            var relative = paths.ToRelative(file);
            if (paths.IsDenied(relative))
                continue;

            var info = new FileInfo(file);
            if (info.Length > _options.MaxFileBytes)
                continue;

            string[] lines;
            try
            {
                lines = File.ReadAllLines(file);
            }
            catch (IOException)
            {
                continue;
            }

            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    var preview = lines[i].Trim();
                    hits.Add(new WorkspaceSearchHit(relative, i + 1, preview.Length > 220 ? preview[..220] : preview));
                    if (hits.Count >= 100)
                        break;
                }
            }
        }

        return hits;
    }

    public async Task<IReadOnlyList<WorkspaceChangeInfo>> ChangesAsync(string projectPath, CancellationToken ct)
    {
        var rows = await db.WorkspaceChanges.AsNoTracking()
            .Where(c => c.ProjectPath == projectPath)
            .OrderByDescending(c => c.CreatedAt)
            .Take(200)
            .ToListAsync(ct);

        return rows.Select(ToInfo).ToList();
    }

    public async Task<WorkspaceChangeInfo> UndoAsync(Guid changeId, Guid? userId, CancellationToken ct)
    {
        var change = await db.WorkspaceChanges.FirstOrDefaultAsync(c => c.Id == changeId, ct)
            ?? throw new WorkspaceException(404, "Change not found.");

        if (change.IsUndone)
            throw new WorkspaceException(409, "That change was already undone.");

        WorkspaceChangeInfo result;

        switch (change.Kind)
        {
            case WorkspaceChangeKind.Create:
            case WorkspaceChangeKind.Update:
            case WorkspaceChangeKind.ManualUpdate:
                if (change.BackupPath is null)
                {
                    // Created file: remove it (moved to trash, so it stays undoable).
                    result = await DeleteAsync(change.Path, change.AfterHash, change.ProjectPath, userId, null, ct);
                }
                else
                {
                    var backup = Path.Combine(paths.Root, change.BackupPath.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(backup))
                        throw new WorkspaceException(409, "The backup for this change is missing.");

                    var content = await File.ReadAllTextAsync(backup, ct);
                    result = await WriteAsync(
                        change.Path, content, change.AfterHash, change.ProjectPath, userId, null, manual: true, ct);
                }
                break;

            case WorkspaceChangeKind.Delete:
                if (change.BackupPath is null)
                    throw new WorkspaceException(409, "The deleted file could not be found.");
                var trashed = Path.Combine(paths.Root, change.BackupPath.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(trashed))
                    throw new WorkspaceException(409, "The deleted file could not be found.");
                result = await WriteAsync(
                    change.Path,
                    await File.ReadAllTextAsync(trashed, ct),
                    expectedHash: null,
                    change.ProjectPath,
                    userId,
                    null,
                    manual: true,
                    ct);
                break;

            case WorkspaceChangeKind.Rename:
                if (change.PreviousPath is null)
                    throw new WorkspaceException(409, "The original path is unknown.");
                result = await MoveAsync(change.Path, change.PreviousPath, change.ProjectPath, userId, null, ct);
                break;

            default:
                throw new WorkspaceException(400, "That change cannot be undone.");
        }

        change.IsUndone = true;
        await db.SaveChangesAsync(ct);
        return result;
    }

    /// <summary>Text tree for the model prompt; paths are relative to the project.</summary>
    public string BuildTreeSnapshot(string projectPath, int maxChars)
    {
        var absolute = paths.Resolve(projectPath);
        if (!Directory.Exists(absolute))
            return string.Empty;

        var builder = new StringBuilder();
        builder.AppendLine($"{projectPath.Split('/')[^1]}/");

        var count = 0;
        Walk(absolute, 1);

        var text = builder.ToString();
        return text.Length <= maxChars ? text : text[..maxChars];

        void Walk(string directory, int depth)
        {
            if (depth > 4 || builder.Length >= maxChars || count >= _options.MaxTreeEntries)
                return;

            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(directory).EnumerateFileSystemInfos()
                    .OrderByDescending(e => e is DirectoryInfo)
                    .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase);
            }
            catch (IOException)
            {
                return;
            }

            foreach (var entry in entries)
            {
                if (builder.Length >= maxChars || count++ >= _options.MaxTreeEntries)
                    return;

                var relative = paths.ToRelative(entry.FullName);
                if (paths.IsDenied(relative) || entry.LinkTarget is not null)
                    continue;

                var name = entry.Name;
                builder.Append(new string(' ', depth * 2));
                if (entry is DirectoryInfo)
                {
                    builder.AppendLine(name + "/");
                    Walk(entry.FullName, depth + 1);
                }
                else
                {
                    builder.AppendLine(name);
                }
            }
        }
    }

    public string BuildChangeSummary(WorkspaceChangeInfo change) => change.Kind switch
    {
        "Create" => $"created {change.Path} ({change.Bytes} bytes)",
        "Delete" => $"deleted {change.Path}",
        "Rename" => $"renamed {change.PreviousPath} to {change.Path}",
        _ => $"updated {change.Path} ({change.Bytes} bytes)"
    };

    private string BackupExisting(string absolute, Guid changeId, string relative)
    {
        var backupRelative = $".rudra/backups/{changeId:N}/{relative}";
        var backupAbsolute = Path.Combine(paths.Root, backupRelative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(backupAbsolute)!);
        File.Copy(absolute, backupAbsolute, overwrite: true);
        return backupRelative;
    }

    private string TrashPath(Guid changeId, string relative)
    {
        var trashRelative = $".rudra/trash/{changeId:N}/{relative}";
        return Path.Combine(paths.Root, trashRelative.Replace('/', Path.DirectorySeparatorChar));
    }

    private static WorkspaceChangeInfo ToInfo(WorkspaceChange change) => new(
        change.Id,
        change.Path,
        change.PreviousPath,
        change.Kind.ToString(),
        change.Bytes,
        change.CreatedAt,
        change.IsUndone,
        change.AfterHash);

    private static bool LooksBinary(byte[] buffer)
    {
        var limit = Math.Min(buffer.Length, 8_192);
        for (var i = 0; i < limit; i++)
        {
            if (buffer[i] == 0)
                return true;
        }
        return false;
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string Sha256File(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}
