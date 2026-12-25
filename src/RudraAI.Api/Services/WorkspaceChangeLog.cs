using Microsoft.EntityFrameworkCore;
using RudraAI.Api.Data;
using RudraAI.Api.Entities;

namespace RudraAI.Api.Services;

/// <summary>Records of every change. Separate from the disk work so that can be tested without a database.</summary>
public interface IWorkspaceChangeLog
{
    /// <summary>Saves the record and marks <paramref name="undone"/> as undone, both or neither.</summary>
    Task AddAsync(WorkspaceChange change, WorkspaceChange? undone, CancellationToken ct);

    /// <summary>Takes back <see cref="AddAsync"/> when the change on disk failed.</summary>
    Task RemoveAsync(WorkspaceChange change, WorkspaceChange? undone);

    Task<WorkspaceChange?> FindAsync(Guid id, CancellationToken ct);

    /// <summary>Renames in the same project after the given change, oldest first.</summary>
    Task<IReadOnlyList<WorkspaceChange>> RenamesAfterAsync(WorkspaceChange change, CancellationToken ct);

    Task<IReadOnlyList<WorkspaceChange>> LatestAsync(string projectPath, int count, CancellationToken ct);
}

internal sealed class WorkspaceChangeLog(RudraDbContext db) : IWorkspaceChangeLog
{
    public async Task AddAsync(WorkspaceChange change, WorkspaceChange? undone, CancellationToken ct)
    {
        db.WorkspaceChanges.Add(change);
        if (undone is not null)
            undone.IsUndone = true;

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            // An agent run keeps using this context: its next save must not write this record after all.
            db.Entry(change).State = EntityState.Detached;
            if (undone is not null)
                undone.IsUndone = false;
            throw;
        }
    }

    public async Task RemoveAsync(WorkspaceChange change, WorkspaceChange? undone)
    {
        db.WorkspaceChanges.Remove(change);
        if (undone is not null)
            undone.IsUndone = false;
        await db.SaveChangesAsync(CancellationToken.None);
    }

    public Task<WorkspaceChange?> FindAsync(Guid id, CancellationToken ct)
        => db.WorkspaceChanges.FirstOrDefaultAsync(c => c.Id == id, ct);

    public async Task<IReadOnlyList<WorkspaceChange>> RenamesAfterAsync(WorkspaceChange change, CancellationToken ct)
        => await db.WorkspaceChanges.AsNoTracking()
            .Where(c => c.ProjectPath == change.ProjectPath
                        && c.Kind == WorkspaceChangeKind.Rename
                        && c.CreatedAt > change.CreatedAt)
            .OrderBy(c => c.CreatedAt)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<WorkspaceChange>> LatestAsync(string projectPath, int count, CancellationToken ct)
        => await db.WorkspaceChanges.AsNoTracking()
            .Where(c => c.ProjectPath == projectPath)
            .OrderByDescending(c => c.CreatedAt)
            .Take(count)
            .ToListAsync(ct);
}
