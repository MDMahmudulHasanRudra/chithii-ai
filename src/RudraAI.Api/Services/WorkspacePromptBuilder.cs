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
        builder.AppendLine("- READ a file before you change it. Then WRITE it again with all of its content, not only the changed lines.");
        builder.AppendLine("- Prefer small files. If a file is long, write it in parts with WRITE then APPEND.");
        builder.AppendLine("- Use forward slashes in paths.");
        builder.AppendLine("- These names are protected and always refused: .git, node_modules, build, dist, bin, obj, vendor, .next, .env, key files.");
        builder.AppendLine("- If the request is a question, answer it in the SUMMARY of DONE.");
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

    /// <param name="unfinishedFile">File whose first part is kept while the model writes the rest.</param>
    /// <param name="correction">What was wrong with the last reply. The observation stays, because the model still needs it.</param>
    public string TurnPrompt(
        string tree,
        IReadOnlyList<WorkspacePlanItem>? plan,
        IReadOnlySet<string> completed,
        IEnumerable<string> recent,
        string observation,
        string? nextFile = null,
        string? unfinishedFile = null,
        string? correction = null)
    {
        var builder = new StringBuilder();
        builder.AppendLine("PROJECT FILES (paths are relative to the project):");
        builder.AppendLine(string.IsNullOrEmpty(tree) ? "(empty project)" : tree.TrimEnd());
        builder.AppendLine();

        if (plan is { Count: > 0 })
        {
            builder.Append(PlanText(plan, completed));
            builder.AppendLine();
        }

        if (unfinishedFile is not null)
        {
            builder.AppendLine($"UNFINISHED FILE: {unfinishedFile}");
            builder.AppendLine($"Send the rest of {unfinishedFile} now with ACTION: APPEND.");
            builder.AppendLine();
        }
        else if (!string.IsNullOrWhiteSpace(nextFile))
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
                builder.AppendLine($"- {line}");
            builder.AppendLine();
        }

        builder.AppendLine("OBSERVATION:");
        builder.AppendLine(observation);
        builder.AppendLine();

        if (correction is not null)
        {
            builder.AppendLine(correction);
            builder.AppendLine();
        }
        else if (plan is not { Count: > 0 } && unfinishedFile is null)
        {
            builder.AppendLine("When the whole request is done, reply with ACTION: DONE and a SUMMARY line.");
            builder.AppendLine();
        }

        builder.Append("NEXT ACTION:");
        return builder.ToString();
    }

    public static string PlanText(IReadOnlyList<WorkspacePlanItem> plan, IReadOnlySet<string> completed)
    {
        var builder = new StringBuilder("PLAN:\n");
        foreach (var item in plan)
            builder.AppendLine($"{(completed.Contains(Normalize(item.Path)) ? "[x]" : "[ ]")} {item.Path}" +
                               (string.IsNullOrWhiteSpace(item.Purpose) ? "" : $" — {item.Purpose}"));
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
            Reply again with exactly one action and nothing else. The first line must be ACTION: and its name.
            """;

    /// <summary>Asks for the rest of a file that did not fit in one reply.</summary>
    public string ContinuePrompt(string path, string kept)
    {
        var lines = kept.TrimEnd('\n').Split('\n');
        return $"""
            {path} did not fit in one reply. Its first {lines.Length} lines are kept, but the file is not finished or saved yet.
            They end with:
            {string.Join('\n', lines[^Math.Min(12, lines.Length)..])}

            Send only the lines that come after these, with ACTION: APPEND, PATH: {path}, CONTENT: and a final {WorkspaceActionParser.EndMarker} line.
            """;
    }

    /// <summary>
    /// Rough token count on the safe side: most code has more than three bytes per token, but in tables of
    /// numbers every digit is a token.
    /// </summary>
    public static int EstimateTokens(string text)
        => Math.Max(Encoding.UTF8.GetByteCount(text) / 3 + 1, ChatPromptBuilder.EstimateTokens(text));

    /// <summary>The longest start of the text with at most this many tokens.</summary>
    public static string CutToTokens(string text, int budget)
    {
        var low = 0;
        var high = text.Length;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (EstimateTokens(text[..middle]) <= budget)
                low = middle;
            else
                high = middle - 1;
        }
        return WorkspaceText.Cut(text, low);
    }

    /// <summary>
    /// How many tokens of a file can be shown so that the model still has room to write the whole file back.
    /// </summary>
    public static int FileBudget(int contextSize, string systemPrompt, string planText)
    {
        // 1,000 tokens hold the file list, the recent actions and the fixed text of a turn.
        var free = contextSize - EstimateTokens(systemPrompt) - EstimateTokens(planText) - 1_000;
        return Math.Clamp(free * 4 / 9, 500, 8_000);
    }

    public static string Normalize(string path)
    {
        var normalized = path.Replace('\\', '/').Trim();
        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized[2..];
        return normalized.ToLowerInvariant();
    }
}
