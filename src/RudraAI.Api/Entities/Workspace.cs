namespace RudraAI.Api.Entities;

public enum WorkspaceRunMode
{
    Chat,
    Build
}

public enum WorkspaceRunStatus
{
    Queued,
    Planning,
    AwaitingPlanApproval,
    Running,
    Completed,
    Failed,
    Cancelled
}

public enum WorkspaceStepKind
{
    Note,
    Action,
    Observation,
    File,
    Plan,
    Error
}

public enum WorkspaceChangeKind
{
    Create,
    Update,
    Delete,
    Rename,
    ManualUpdate
}

public class WorkspaceRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? UserId { get; set; }
    public User? User { get; set; }

    /// <summary>Project directory relative to the workspace root, e.g. "todo-app".</summary>
    public string ProjectPath { get; set; } = string.Empty;
    public string Prompt { get; set; } = string.Empty;
    public WorkspaceRunMode Mode { get; set; } = WorkspaceRunMode.Chat;
    public WorkspaceRunStatus Status { get; set; } = WorkspaceRunStatus.Queued;
    public string? PlanJson { get; set; }
    public string? ModelSlug { get; set; }
    public string? Error { get; set; }

    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    public ICollection<WorkspaceStep> Steps { get; set; } = [];
}

public class WorkspaceStep
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RunId { get; set; }
    public WorkspaceRun? Run { get; set; }

    /// <summary>Monotonic index within the run, used for replay.</summary>
    public int Index { get; set; }
    public WorkspaceStepKind Kind { get; set; }
    public string? Path { get; set; }
    public string Summary { get; set; } = string.Empty;
    public string? Detail { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class WorkspaceChange
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? UserId { get; set; }
    public Guid? RunId { get; set; }
    public WorkspaceRun? Run { get; set; }

    public string ProjectPath { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string? PreviousPath { get; set; }
    public WorkspaceChangeKind Kind { get; set; }

    /// <summary>Backup of the previous content, relative to the workspace root.</summary>
    public string? BackupPath { get; set; }
    public string? BeforeHash { get; set; }
    public string? AfterHash { get; set; }
    public long Bytes { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>False once an undo consumed this change.</summary>
    public bool IsUndone { get; set; }
}
