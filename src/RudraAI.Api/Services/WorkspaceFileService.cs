using System.IO.Enumeration;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using RudraAI.Api.Data;
using RudraAI.Api.Entities;
using RudraAI.Api.Options;

namespace RudraAI.Api.Services;

/// <summary><see cref="WorkspaceFiles"/> with its change log in the database.</summary>
public sealed class WorkspaceFileService(
    WorkspacePathResolver paths,
    RudraDbContext db,
    IOptions<WorkspaceOptions> options) : WorkspaceFiles(paths, new WorkspaceChangeLog(db), options);

/// <summary>
/// The only component allowed to touch the workspace filesystem. Every mutation is
/// backed up under <c>.rudra</c> and written to the change log so it can be undone.
/// The record is saved before the file changes, so a file can never change without one.
/// </summary>
public class WorkspaceFiles(
    WorkspacePathResolver paths,
    IWorkspaceChangeLog log,
    IOptions<WorkspaceOptions> options)
{
    // One change at a time, so another request cannot get between a hash check and the write that follows it.
    private static readonly SemaphoreSlim Changing = new(1, 1);

    private readonly WorkspaceOptions _options = options.Value;

    public WorkspaceRootInfo GetRootInfo()
    {
        var exists = Directory.Exists(paths.Root);
        var writable = false;

        if (exists)
        {
            try
            {
                var probe = Path.Combine(paths.Root, $"{WorkspacePathResolver.InternalName}-write-{Guid.NewGuid():N}");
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

    internal bool FileExists(string workspacePath) => File.Exists(paths.Resolve(workspacePath));

    internal bool FolderExists(string workspacePath) => Directory.Exists(paths.Resolve(workspacePath));

    /// <inheritdoc cref="WorkspacePathResolver.Describe"/>
    internal (int StatusCode, string Message) Describe(Exception ex) => paths.Describe(ex);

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

        using var stream = new FileStream(absolute, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var complete = stream.Length <= maxBytes;
        var buffer = new byte[Math.Min(stream.Length, maxBytes)];
        var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (read != buffer.Length)
            Array.Resize(ref buffer, read);

        var (_, content) = WorkspaceText.Decode(buffer, complete)
            ?? throw new WorkspaceException(415, "Binary files are not supported.");

        return new WorkspaceFileContent(
            paths.ToRelative(absolute),
            WorkspaceText.Cut(content, _options.MaxReadChars),
            complete ? Sha256(buffer) : Sha256File(absolute),
            info.Length,
            info.LastWriteTimeUtc,
            Truncated: !complete || content.Length > _options.MaxReadChars);
    }

    /// <summary>
    /// Writes a whole file. To replace one that exists, <paramref name="expectedHash"/> must be the hash of the
    /// version the caller has seen; without a hash only a new file can be created.
    /// </summary>
    public Task<WorkspaceChangeInfo> WriteAsync(
        string? workspacePath,
        string content,
        string? expectedHash,
        string projectPath,
        Guid? userId,
        Guid? runId,
        bool manual,
        CancellationToken ct) => ExclusiveAsync(async () =>
    {
        var absolute = ResolveFile(workspacePath);
        var existing = LoadForEdit(absolute);

        if (existing is null && expectedHash is not null)
            throw new WorkspaceException(409, "The file no longer exists on disk.");
        if (existing is not null && expectedHash is null)
            throw new WorkspaceException(409, "A file with that name already exists. Open it to change it.");
        if (existing is not null && !SameHash(Sha256(existing.Value.Bytes), expectedHash))
            throw new WorkspaceException(409, "The file changed on disk since it was opened. Reload it before saving.");
        if (existing?.Content.Length > _options.MaxReadChars)
            throw new WorkspaceException(413, "This file is too long to edit here. Only its first part is shown, so saving would lose the rest.");
        // Saved once, it could never be edited here again.
        if (manual && content.Length > _options.MaxReadChars)
            throw new WorkspaceException(413, $"The text is longer than {_options.MaxReadChars:N0} characters, the most that can be edited here. Split it into smaller files.");

        var bytes = (existing?.Format ?? WorkspaceText.Default).Encode(content);
        CheckSize(bytes.Length);

        var kind = existing is null ? WorkspaceChangeKind.Create
            : manual ? WorkspaceChangeKind.ManualUpdate
            : WorkspaceChangeKind.Update;
        return await PutAsync(absolute, NewChange(kind, projectPath, userId, runId), stream => stream.Write(bytes), absolute, null, ct);
    }, ct);

    /// <summary>Adds lines to the end of a file, or creates it. The bytes already there are not touched.</summary>
    public Task<WorkspaceChangeInfo> AppendAsync(
        string? workspacePath,
        string content,
        string projectPath,
        Guid? userId,
        Guid? runId,
        CancellationToken ct) => ExclusiveAsync(async () =>
    {
        var absolute = ResolveFile(workspacePath);
        var existing = LoadForEdit(absolute);

        // Without this, the first new line would continue the last old one: "// note" + "run();".
        if (existing is { Content.Length: > 0 } && !existing.Value.Content.EndsWith('\n'))
            content = "\n" + content;

        var before = existing?.Bytes ?? [];
        var added = (existing?.Format ?? WorkspaceText.Default).Encode(content, withMark: before.Length == 0);
        CheckSize((long)before.Length + added.Length);

        var kind = existing is null ? WorkspaceChangeKind.Create : WorkspaceChangeKind.Update;
        return await PutAsync(absolute, NewChange(kind, projectPath, userId, runId), stream =>
        {
            stream.Write(before);
            stream.Write(added);
        }, absolute, null, ct);
    }, ct);

    public Task<WorkspaceChangeInfo> DeleteAsync(
        string? workspacePath,
        string? expectedHash,
        string projectPath,
        Guid? userId,
        Guid? runId,
        CancellationToken ct) => ExclusiveAsync(() =>
    {
        var absolute = ResolveFile(workspacePath);
        if (!File.Exists(absolute))
            throw new WorkspaceException(404, "File not found.");
        if (expectedHash is not null && !SameHash(Sha256File(absolute), expectedHash))
            throw new WorkspaceException(409, "The file changed on disk since it was opened.");

        return TrashAsync(absolute, NewChange(WorkspaceChangeKind.Delete, projectPath, userId, runId), null, ct);
    }, ct);

    public Task<WorkspaceChangeInfo> MoveAsync(
        string? fromPath,
        string? toPath,
        string projectPath,
        Guid? userId,
        Guid? runId,
        CancellationToken ct) => ExclusiveAsync(
        () => RenameAsync(fromPath, toPath, NewChange(WorkspaceChangeKind.Rename, projectPath, userId, runId), null, ct), ct);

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
        var hits = new List<WorkspaceSearchHit>();
        var scanned = 0;

        foreach (var file in FilesIn(absolute))
        {
            if (hits.Count >= 100 || scanned++ >= 2_000)
                break;

            string[] lines;
            try
            {
                if (new FileInfo(file).Length > _options.MaxFileBytes || WorkspaceText.Decode(File.ReadAllBytes(file)) is not var (_, content))
                    continue;
                lines = content.Split('\n');
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            for (var i = 0; i < lines.Length && hits.Count < 100; i++)
            {
                if (lines[i].Contains(query, StringComparison.OrdinalIgnoreCase))
                    hits.Add(new WorkspaceSearchHit(paths.ToRelative(file), i + 1, WorkspaceText.Cut(lines[i].Trim(), 220)));
            }
        }

        return hits;
    }

    /// <summary>Files that may be searched. Protected folders are not entered: node_modules alone would use up the limit.</summary>
    private IEnumerable<string> FilesIn(string absolute)
    {
        if (File.Exists(absolute))
            return [absolute];
        if (!Directory.Exists(absolute))
            return [];

        return new FileSystemEnumerable<string>(
            absolute,
            (ref FileSystemEntry entry) => entry.ToFullPath(),
            new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            })
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory && !paths.IsDeniedName(entry.FileName.ToString()),
            ShouldRecursePredicate = (ref FileSystemEntry entry) => !paths.IsDeniedName(entry.FileName.ToString())
        };
    }

    public async Task<IReadOnlyList<WorkspaceChangeInfo>> ChangesAsync(string projectPath, CancellationToken ct)
        => (await log.LatestAsync(projectPath, 200, ct)).Select(ToInfo).ToList();

    /// <summary>Takes one change back. Refuses when that would lose anything written after it.</summary>
    public Task<WorkspaceChangeInfo> UndoAsync(Guid changeId, Guid? userId, CancellationToken ct) => ExclusiveAsync(async () =>
    {
        var change = await log.FindAsync(changeId, ct)
            ?? throw new WorkspaceException(404, "Change not found.");

        if (change.IsUndone)
            throw new WorkspaceException(409, "That change was already undone.");

        WorkspaceChange Undo(WorkspaceChangeKind kind) => NewChange(kind, change.ProjectPath, userId, null);

        switch (change.Kind)
        {
            case WorkspaceChangeKind.Create:
            case WorkspaceChangeKind.Update:
            case WorkspaceChangeKind.ManualUpdate:
            {
                var absolute = ResolveFile(FollowRenames(change.Path, await log.RenamesAfterAsync(change, ct)));
                if (!File.Exists(absolute))
                    throw new WorkspaceException(409, "The file is no longer there. If it was deleted, undo the delete first.");
                if (!SameHash(Sha256File(absolute), change.AfterHash))
                    throw new WorkspaceException(409, "The file was changed after this. Undo the newer change first, so nothing is lost.");

                // A created file goes to the trash, so this undo can be undone too.
                if (change.BackupPath is null)
                    return await TrashAsync(absolute, Undo(WorkspaceChangeKind.Delete), change, ct);

                return await RestoreAsync(absolute, change, Undo(WorkspaceChangeKind.ManualUpdate), ct);
            }

            case WorkspaceChangeKind.Delete:
            {
                var absolute = paths.ResolveForWrite(change.Path);
                if (File.Exists(absolute) || Directory.Exists(absolute))
                    throw new WorkspaceException(409, "Another file now has this name. Rename or delete it first.");

                return await RestoreAsync(absolute, change, Undo(WorkspaceChangeKind.Create), ct);
            }

            case WorkspaceChangeKind.Rename when change.PreviousPath is not null:
                var current = FollowRenames(change.Path, await log.RenamesAfterAsync(change, ct));
                return await RenameAsync(current, change.PreviousPath, Undo(WorkspaceChangeKind.Rename), change, ct);

            default:
                throw new WorkspaceException(400, "That change cannot be undone.");
        }
    }, ct);

    /// <summary>File list for the model prompt, one full project path per line. Empty for an empty project.</summary>
    public string BuildTreeSnapshot(string projectPath, int maxChars)
    {
        const string more = "(more files are not shown; use LIST)";

        var absolute = paths.Resolve(projectPath);
        if (!Directory.Exists(absolute))
            return string.Empty;

        var lines = new List<string>();
        var room = maxChars - more.Length;
        if (!Walk(absolute, string.Empty, 1))
            lines.Add(more);
        return string.Join('\n', lines);

        bool Walk(string directory, string prefix, int depth)
        {
            List<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(directory).EnumerateFileSystemInfos()
                    .Where(e => !paths.IsDeniedName(e.Name) && e.LinkTarget is null)
                    .OrderByDescending(e => e is DirectoryInfo)
                    .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return true;
            }

            foreach (var entry in entries)
            {
                var line = prefix + entry.Name + (entry is DirectoryInfo ? "/" : string.Empty);
                room -= line.Length + 1;
                if (room < 0 || lines.Count >= _options.MaxTreeEntries)
                    return false;

                lines.Add(line);
                if (entry is DirectoryInfo && depth < 4 && !Walk(entry.FullName, line, depth + 1))
                    return false;
            }

            return true;
        }
    }

    public string BuildChangeSummary(WorkspaceChangeInfo change) => change.Kind switch
    {
        "Create" => $"created {change.Path} ({change.Bytes} bytes)",
        "Delete" => $"deleted {change.Path}",
        "Rename" => $"renamed {change.PreviousPath} to {change.Path}",
        _ => $"updated {change.Path} ({change.Bytes} bytes)"
    };

    private static async Task<T> ExclusiveAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        await Changing.WaitAsync(ct);
        try
        {
            return await action();
        }
        finally
        {
            Changing.Release();
        }
    }

    private string ResolveFile(string? workspacePath)
    {
        var absolute = paths.ResolveForWrite(workspacePath);
        return Directory.Exists(absolute) ? throw new WorkspaceException(400, "That path is a folder.") : absolute;
    }

    /// <summary>The current file, or null when there is none. Refuses files that an edit would damage.</summary>
    private (byte[] Bytes, WorkspaceText Format, string Content)? LoadForEdit(string absolute)
    {
        if (!File.Exists(absolute))
            return null;

        CheckSize(new FileInfo(absolute).Length);
        var bytes = File.ReadAllBytes(absolute);
        var (format, content) = WorkspaceText.Decode(bytes)
            ?? throw new WorkspaceException(415, "Binary files cannot be edited.");
        return (bytes, format, content);
    }

    private void CheckSize(long bytes)
    {
        if (bytes > _options.MaxFileBytes)
            throw new WorkspaceException(413, $"File is too large ({bytes} bytes). Limit is {_options.MaxFileBytes} bytes.");
    }

    private static WorkspaceChange NewChange(WorkspaceChangeKind kind, string projectPath, Guid? userId, Guid? runId)
        => new() { Kind = kind, ProjectPath = projectPath, UserId = userId, RunId = runId };

    /// <summary>
    /// Puts content at a path: backs up what is there, finishes a temporary file next to it, saves the record,
    /// then swaps the file in. A stop or an error at any point leaves the old file in place.
    /// </summary>
    /// <param name="modeFrom">File whose Linux permissions the result keeps, for example an executable script.</param>
    private async Task<WorkspaceChangeInfo> PutAsync(
        string absolute,
        WorkspaceChange change,
        Action<Stream> fill,
        string modeFrom,
        WorkspaceChange? undone,
        CancellationToken ct)
    {
        change.Path = paths.ToRelative(absolute);
        var folder = Path.GetDirectoryName(absolute)!;
        Directory.CreateDirectory(folder);

        var temp = Path.Combine(folder, $"{WorkspacePathResolver.InternalName}-{Guid.NewGuid():N}.tmp");
        string? backup = null;
        var done = false;
        try
        {
            if (File.Exists(absolute))
            {
                (change.BackupPath, backup) = NewBackup("backups", change);
                File.Copy(absolute, backup);
                change.BeforeHash = Sha256File(backup);
            }

            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fill(stream);
                stream.Flush(flushToDisk: true);
            }
            KeepMode(modeFrom, temp);
            change.AfterHash = Sha256File(temp);
            change.Bytes = new FileInfo(temp).Length;

            var result = await RecordAsync(change, () =>
            {
                if (change.BeforeHash is not null && !(File.Exists(absolute) && SameHash(Sha256File(absolute), change.BeforeHash)))
                    throw new WorkspaceException(409, "The file changed on disk while it was being saved. Reload it and try again.");
                File.Move(temp, absolute, overwrite: change.BeforeHash is not null);
            }, undone, ct);
            done = true;
            return result;
        }
        finally
        {
            TryDelete(temp);
            if (!done && backup is not null)
                TryDelete(backup);
        }
    }

    private Task<WorkspaceChangeInfo> RestoreAsync(string absolute, WorkspaceChange undone, WorkspaceChange change, CancellationToken ct)
    {
        var backup = undone.BackupPath is null ? null : paths.ResolveBackup(undone.BackupPath);
        if (!File.Exists(backup))
            throw new WorkspaceException(409, "The backup for this change is missing.");

        return PutAsync(absolute, change, stream =>
        {
            using var source = File.OpenRead(backup);
            source.CopyTo(stream);
        }, backup, undone, ct);
    }

    private Task<WorkspaceChangeInfo> TrashAsync(string absolute, WorkspaceChange change, WorkspaceChange? undone, CancellationToken ct)
    {
        change.Path = paths.ToRelative(absolute);
        change.BeforeHash = Sha256File(absolute);
        (change.BackupPath, var trash) = NewBackup("trash", change);
        return RecordAsync(change, () => File.Move(absolute, trash), undone, ct);
    }

    private Task<WorkspaceChangeInfo> RenameAsync(
        string? fromPath, string? toPath, WorkspaceChange change, WorkspaceChange? undone, CancellationToken ct)
    {
        var from = paths.Resolve(fromPath, allowRoot: false);
        var to = paths.ResolveForWrite(toPath);
        var isFolder = Directory.Exists(from);

        if (!isFolder && !File.Exists(from))
            throw new WorkspaceException(404, "Source not found.");
        if (to.StartsWith(from + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new WorkspaceException(400, "A folder cannot be moved into itself.");
        if ((File.Exists(to) || Directory.Exists(to)) && !IsCaseRename(from, to))
            throw new WorkspaceException(409, "The destination already exists.");

        change.Path = paths.ToRelative(to);
        change.PreviousPath = paths.ToRelative(from);
        return RecordAsync(change, () =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            if (isFolder)
                Directory.Move(from, to);
            else
                File.Move(from, to);
        }, undone, ct);
    }

    /// <summary>True for App.js to app.js on a disk that ignores case, where the "existing" destination is the file itself.</summary>
    private static bool IsCaseRename(string from, string to)
        => string.Equals(from, to, StringComparison.OrdinalIgnoreCase)
           && !Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(to)!).Contains(to, StringComparer.Ordinal);

    /// <summary>Saves the record first and then changes the disk. When the disk refuses, the record is removed again.</summary>
    private async Task<WorkspaceChangeInfo> RecordAsync(WorkspaceChange change, Action apply, WorkspaceChange? undone, CancellationToken ct)
    {
        await log.AddAsync(change, undone, ct);
        try
        {
            apply();
        }
        catch
        {
            try
            {
                await log.RemoveAsync(change, undone);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Report the disk error, not this one. The extra record is harmless: undo compares hashes first.
            }
            throw;
        }
        return ToInfo(change);
    }

    /// <summary>Where a path from the change log is now, after later renames of the file or a folder above it.</summary>
    internal static string FollowRenames(string path, IEnumerable<WorkspaceChange> renames)
    {
        foreach (var rename in renames)
        {
            if (path == rename.PreviousPath)
                path = rename.Path;
            else if (rename.PreviousPath is not null && path.StartsWith(rename.PreviousPath + "/", StringComparison.Ordinal))
                path = rename.Path + path[rename.PreviousPath.Length..];
        }
        return path;
    }

    private (string Relative, string Absolute) NewBackup(string kind, WorkspaceChange change)
    {
        var relative = $"{WorkspacePathResolver.InternalName}/{kind}/{change.Id:N}/{change.Path}";
        var absolute = paths.ResolveBackup(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(absolute)!);
        return (relative, absolute);
    }

    private static void KeepMode(string from, string to)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(from))
            return;

        try
        {
            File.SetUnixFileMode(to, File.GetUnixFileMode(from));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Some Docker mounts have no Linux permissions. The content is what matters.
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only a leftover; its name is protected, so it is never listed.
        }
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

    private static bool SameHash(string hash, string? other) => string.Equals(hash, other, StringComparison.OrdinalIgnoreCase);

    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string Sha256File(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}
