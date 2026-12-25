namespace RudraAI.Api.Options;

/// <summary>
/// Filesystem workspace exposed to the code agent. Only this directory (bind-mounted
/// into the container) can be read or written; every path is validated against it.
/// </summary>
public sealed class WorkspaceOptions
{
    /// <summary>Container path of the mounted workspace root.</summary>
    public string Root { get; set; } = "/workspace";

    /// <summary>Host path shown in the UI (the container cannot see it directly).</summary>
    public string DisplayRoot { get; set; } = "./workspace";

    public long MaxFileBytes { get; set; } = 1_048_576;
    public int MaxReadChars { get; set; } = 200_000;
    public int MaxTreeEntries { get; set; } = 2_000;
    public int MaxSteps { get; set; } = 200;
    public int MaxFilesPerBuild { get; set; } = 60;
    public int MaxRunMinutes { get; set; } = 90;
    public int PlanApprovalMinutes { get; set; } = 60;
    public int MaxOutputTokens { get; set; } = 4_096;
    public double Temperature { get; set; } = 0.2;
    public double TopP { get; set; } = 0.9;
    public int RequiredContextSize { get; set; } = 8_192;

    /// <summary>Segments that must never be read, written or even listed.</summary>
    public string[] DeniedSegments { get; set; } =
    [
        ".git", ".svn", ".hg",
        "node_modules", "bin", "obj", "dist", "build", ".next", "__pycache__",
        ".venv", "venv", "vendor",
        ".rudra",
        ".ssh", ".aws", ".gnupg"
    ];

    /// <summary>Name patterns of files and folders that must never be read or written.</summary>
    public string[] DeniedFilePatterns { get; set; } =
    [
        ".env", ".env.*",
        "*.pem", "*.key", "*.pfx", "*.p12", "*.keystore",
        "id_rsa*", "id_dsa*", "id_ecdsa*", "id_ed25519*", ".git-credentials", ".npmrc"
    ];
}
