using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using RudraAI.Api.Entities;
using RudraAI.Api.Options;
using RudraAI.Api.Services;

namespace RudraAI.Api.Tests.Workspace;

/// <summary>A real temporary workspace folder with one project, "app-one", and a change log in memory.</summary>
internal sealed class WorkspaceFixture : IDisposable
{
    public const string Project = "app-one";

    private readonly string _base = Path.Combine(Path.GetTempPath(), "rudra-ws-" + Guid.NewGuid().ToString("N"));

    private readonly List<string> _links = [];

    public WorkspaceFixture(Action<WorkspaceOptions>? configure = null)
    {
        Root = Path.Combine(_base, "workspace");
        Outside = Path.Combine(_base, "outside");
        Directory.CreateDirectory(Path.Combine(Root, Project));
        Directory.CreateDirectory(Outside);

        Options = new WorkspaceOptions { Root = Root };
        configure?.Invoke(Options);
        var options = Microsoft.Extensions.Options.Options.Create(Options);
        Paths = new WorkspacePathResolver(options, NullLogger<WorkspacePathResolver>.Instance);
        Files = new WorkspaceFiles(Paths, Changes, options);
    }

    public string Root { get; }
    public string Outside { get; }
    public WorkspaceOptions Options { get; }
    public WorkspacePathResolver Paths { get; }
    public FakeChangeLog Changes { get; } = new();
    public WorkspaceFiles Files { get; }

    public string Absolute(string relative) => Path.Combine(Root, Project, relative.Replace('/', Path.DirectorySeparatorChar));

    public void Put(string relative, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Absolute(relative))!);
        File.WriteAllBytes(Absolute(relative), bytes);
    }

    public void Put(string relative, string text) => Put(relative, Encoding.UTF8.GetBytes(text));

    public byte[] Bytes(string relative) => File.ReadAllBytes(Absolute(relative));
    public string Text(string relative) => Encoding.UTF8.GetString(Bytes(relative));
    public bool Exists(string relative) => File.Exists(Absolute(relative));

    public string Hash(string relative) => Files.Read($"{Project}/{relative}").Hash;

    /// <summary>Saves like the web editor does: with the hash of the version that was opened.</summary>
    public Task<WorkspaceChangeInfo> SaveAsync(string relative, string content, CancellationToken ct = default)
        => Files.WriteAsync($"{Project}/{relative}", content, Exists(relative) ? Hash(relative) : null, Project, null, null, manual: true, ct);

    public Task<WorkspaceChangeInfo> AppendAsync(string relative, string content)
        => Files.AppendAsync($"{Project}/{relative}", content, Project, null, null, default);

    public Task<WorkspaceChangeInfo> DeleteAsync(string relative)
        => Files.DeleteAsync($"{Project}/{relative}", null, Project, null, null, default);

    public Task<WorkspaceChangeInfo> MoveAsync(string from, string to)
        => Files.MoveAsync($"{Project}/{from}", $"{Project}/{to}", Project, null, null, default);

    public Task<WorkspaceChangeInfo> UndoAsync(WorkspaceChangeInfo change) => Files.UndoAsync(change.Id, null, default);

    public List<WorkspaceChange> Log() => Changes.Rows;

    /// <summary>Every file in the project, to prove that nothing extra is left behind.</summary>
    public string[] ProjectFiles() => Directory.EnumerateFiles(Path.Combine(Root, Project), "*", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(Path.Combine(Root, Project), f).Replace('\\', '/')).Order().ToArray();

    /// <summary>Links a folder to one outside the workspace. Junctions need no administrator rights on Windows.</summary>
    public void LinkFolderOutside(string relative)
    {
        _links.Add(Absolute(relative));
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(Absolute(relative), Outside);
            return;
        }

        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            "cmd.exe", ["/c", "mklink", "/J", Absolute(relative), Outside]) { CreateNoWindow = true, RedirectStandardOutput = true })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    /// <summary>Links a file to one outside. Returns false when Windows does not allow it for this user.</summary>
    public bool TryLinkFileOutside(string relative, string target)
    {
        try
        {
            File.CreateSymbolicLink(Absolute(relative), Path.Combine(Outside, target));
            return true;
        }
        catch (Exception ex) when (OperatingSystem.IsWindows() && ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        // Remove links on their own first: a recursive delete stops at a junction on Windows.
        foreach (var link in _links)
        {
            if (OperatingSystem.IsWindows())
                Directory.Delete(link);
            else
                File.Delete(link);
        }
        Directory.Delete(_base, recursive: true);
    }
}

/// <summary>Change log without a database. Set <see cref="BeforeSave"/> to make saving fail.</summary>
internal sealed class FakeChangeLog : IWorkspaceChangeLog
{
    public List<WorkspaceChange> Rows { get; } = [];
    public Action? BeforeSave { get; set; }

    public Task AddAsync(WorkspaceChange change, WorkspaceChange? undone, CancellationToken ct)
    {
        BeforeSave?.Invoke();
        ct.ThrowIfCancellationRequested();
        Rows.Add(change);
        if (undone is not null)
            undone.IsUndone = true;
        return Task.CompletedTask;
    }

    public Task RemoveAsync(WorkspaceChange change, WorkspaceChange? undone)
    {
        Rows.Remove(change);
        if (undone is not null)
            undone.IsUndone = false;
        return Task.CompletedTask;
    }

    public Task<WorkspaceChange?> FindAsync(Guid id, CancellationToken ct) => Task.FromResult(Rows.Find(c => c.Id == id));

    public Task<IReadOnlyList<WorkspaceChange>> RenamesAfterAsync(WorkspaceChange change, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<WorkspaceChange>>(
            Rows.SkipWhile(c => c != change).Skip(1).Where(c => c.Kind == WorkspaceChangeKind.Rename).ToList());

    public Task<IReadOnlyList<WorkspaceChange>> LatestAsync(string projectPath, int count, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<WorkspaceChange>>(Rows.AsEnumerable().Reverse().Take(count).ToList());
}
