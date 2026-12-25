using System.Text;
using RudraAI.Api.Entities;

namespace RudraAI.Api.Services;

/// <summary>Builds the strict action protocol and the per-turn context for the coding model.</summary>
public sealed class WorkspacePromptBuilder
{
    public string SystemPrompt(string projectPath, WorkspaceRunMode mode, string request)
    {
        var projectName = projectPath.Split('/')[^1];
        var builder = new StringBuilder();

        builder.AppendLine("You are Rudra Workspace Agent, a coding agent that edits a real project on the local disk.");
        builder.AppendLine();
        builder.AppendLine($"PROJECT: {projectName}");
        builder.AppendLine($"PROJECT PATH: {projectPath}");
        builder.AppendLine();
        builder.AppendLine("USER REQUEST (this is the task; follow it exactly):");
        builder.AppendLine(request.Trim());
        builder.AppendLine();
        builder.AppendLine("HARD RULES");
        builder.AppendLine("- You can only read and write files. There is no terminal and no shell.");
        builder.AppendLine("- All paths are relative to the PROJECT. Never use absolute paths, drive letters or '..'.");
        builder.AppendLine("- Reply with EXACTLY ONE action and nothing else. No preamble, no explanation, no Markdown fences.");
        builder.AppendLine("- Write complete, runnable files. Never use placeholders such as 'rest of the code here'.");
        builder.AppendLine("- Prefer small files. If a file is long, write it in parts with WRITE then APPEND.");
        builder.AppendLine("- Use forward slashes in paths.");
        builder.AppendLine("- Never touch .git, node_modules, build output, .env, key files or .rudra.");
        builder.AppendLine();
        builder.AppendLine("ACTIONS");
        builder.AppendLine("LIST a folder:");
        builder.AppendLine("ACTION: LIST");
        builder.AppendLine("PATH: .");
        builder.AppendLine();
        builder.AppendLine("READ a file:");
        builder.AppendLine("ACTION: READ");
        builder.AppendLine("PATH: src/app.js");
        builder.AppendLine();
        builder.AppendLine("WRITE a complete file (the content ends with a line containing only <<<END>>>):");
        builder.AppendLine("ACTION: WRITE");
        builder.AppendLine("PATH: index.html");
        builder.AppendLine("CONTENT:");
        builder.AppendLine("<!doctype html>");
        builder.AppendLine("<html>...</html>");
        builder.AppendLine("<<<END>>>");
        builder.AppendLine();
        builder.AppendLine("APPEND more content to an existing file (same CONTENT/<<<END>>> shape):");
        builder.AppendLine("ACTION: APPEND");
        builder.AppendLine("PATH: src/app.js");
        builder.AppendLine("CONTENT:");
        builder.AppendLine("// more code");
        builder.AppendLine("<<<END>>>");
        builder.AppendLine();
        builder.AppendLine("Create a folder:");
        builder.AppendLine("ACTION: MKDIR");
        builder.AppendLine("PATH: src/components");
        builder.AppendLine();
        builder.AppendLine("Rename or move:");
        builder.AppendLine("ACTION: MOVE");
        builder.AppendLine("PATH: old.txt");
        builder.AppendLine("TO: new.txt");
        builder.AppendLine();
        builder.AppendLine("Delete a file:");
        builder.AppendLine("ACTION: DELETE");
        builder.AppendLine("PATH: unused.txt");
        builder.AppendLine();
        builder.AppendLine("Search text:");
        builder.AppendLine("ACTION: SEARCH");
        builder.AppendLine("QUERY: fetch(");
        builder.AppendLine("PATH: .");
        builder.AppendLine();
        builder.AppendLine("Finish:");
        builder.AppendLine("ACTION: DONE");
        builder.AppendLine("SUMMARY: one sentence describing what changed");
        builder.AppendLine();
        builder.AppendLine("The <<<END>>> line must be the last line of WRITE and APPEND actions.");
        builder.AppendLine("After <<<END>>> stop immediately. Do not add comments or prose.");

        if (mode == WorkspaceRunMode.Build)
        {
            builder.AppendLine();
            builder.AppendLine("BUILD MODE");
            builder.AppendLine("- First reply with a PLAN action listing every file you will create.");
            builder.AppendLine("ACTION: PLAN");
            builder.AppendLine("FILES:");
            builder.AppendLine("- index.html | page shell");
            builder.AppendLine("- styles.css | layout and theme");
            builder.AppendLine("- app.js | application logic");
            builder.AppendLine("<<<END>>>");
            builder.AppendLine("- PLAN is allowed exactly once, before any file is written.");
            builder.AppendLine("- After the plan is approved, never send PLAN again. Write the files one at a time.");
            builder.AppendLine("- The turn prompt names the next file. Reply with WRITE for that file only.");
            builder.AppendLine("- When all files exist, review the tree and answer DONE.");
        }

        return builder.ToString();
    }

    public string TurnPrompt(
        string tree,
        IReadOnlyList<WorkspacePlanItem>? plan,
        IReadOnlySet<string> completed,
        IEnumerable<string> recent,
        string observation,
        string? nextFile = null)
    {
        var builder = new StringBuilder();
        builder.AppendLine("PROJECT TREE (paths are relative to the project):");
        builder.AppendLine(string.IsNullOrEmpty(tree) ? "(empty project)" : tree.TrimEnd());
        builder.AppendLine();

        if (plan is { Count: > 0 })
        {
            builder.AppendLine("PLAN:");
            foreach (var item in plan)
                builder.AppendLine($"{(completed.Contains(Normalize(item.Path)) ? "[x]" : "[ ]")} {item.Path}" +
                                   (string.IsNullOrWhiteSpace(item.Purpose) ? "" : $" — {item.Purpose}"));
            builder.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(nextFile))
        {
            builder.AppendLine($"NEXT FILE: {nextFile}");
            builder.AppendLine($"Write {nextFile} now with ACTION: WRITE. Do not send PLAN again.");
            builder.AppendLine();
        }
        else if (plan is { Count: > 0 })
        {
            builder.AppendLine("NEXT FILE: none (every planned file exists)");
            builder.AppendLine("Reply with ACTION: DONE and a SUMMARY line.");
            builder.AppendLine();
        }

        var recentList = recent.ToList();
        if (recentList.Count > 0)
        {
            builder.AppendLine("RECENT:");
            foreach (var line in recentList)
                builder.AppendLine($"- {Truncate(line, 400)}");
            builder.AppendLine();
        }

        builder.AppendLine("OBSERVATION:");
        builder.AppendLine(Truncate(observation, 3_000));
        builder.AppendLine();
        builder.Append("NEXT ACTION:");
        return builder.ToString();
    }

    public string PlanPrompt()
        => """
           Create the build plan for the USER REQUEST now. Reply with exactly one PLAN action and nothing else.

           ACTION: PLAN
           FILES:
           - src/app.ts | application code
           <<<END>>>

           Choose 1 to 20 real files that satisfy the request, with paths relative to the project.
           Use the format "- path | short purpose", one file per line. No prose before or after.
           """;

    public string CorrectionPrompt(string error)
        => $"""
            Your previous reply could not be used: {error}

            Reply again with exactly one valid action and nothing else.
            Use ACTION: WRITE with PATH, CONTENT, and a final line containing only <<<END>>>.
            """;

    public static string Normalize(string path)
    {
        var normalized = path.Replace('\\', '/').Trim();
        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized[2..];
        return normalized.ToLowerInvariant();
    }

    private static string Truncate(string value, int limit)
        => value.Length <= limit ? value : value[..limit] + "…";
}
