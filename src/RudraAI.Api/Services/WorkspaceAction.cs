using System.Text;
using System.Text.RegularExpressions;

namespace RudraAI.Api.Services;

/// <summary>
/// One action emitted by the coding model. The text protocol is deliberately simple so
/// small local models (Qwen3, Gemma) can follow it without native tool calling.
/// </summary>
public enum WorkspaceActionKind
{
    List,
    Read,
    Write,
    Append,
    Mkdir,
    Move,
    Delete,
    Search,
    Plan,
    Done
}

public sealed record WorkspacePlanItem(string Path, string Purpose);

public sealed record WorkspaceAction(
    WorkspaceActionKind Kind,
    string? Path = null,
    string? To = null,
    string? Query = null,
    string? Content = null,
    string? Summary = null,
    IReadOnlyList<WorkspacePlanItem>? Plan = null);

public sealed record WorkspaceParseResult(WorkspaceAction? Action, string? Error, string Raw)
{
    public bool Ok => Action is not null;
}

/// <summary>Parses the tagged text protocol described in the workspace system prompt.</summary>
public static partial class WorkspaceActionParser
{
    public const string EndMarker = "<<<END>>>";

    private static readonly string[] ActionNames =
    [
        "LIST", "READ", "WRITE", "APPEND", "MKDIR", "MOVE", "DELETE", "SEARCH", "PLAN", "DONE"
    ];

    public static WorkspaceParseResult Parse(string? raw)
    {
        var text = (raw ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (text.Length == 0)
            return Fail("The reply was empty.", raw);

        // Strip a surrounding Markdown fence, keeping the inner text.
        text = StripFence(text);

        var lines = text.Split('\n');
        var start = -1;
        WorkspaceActionKind kind = default;
        string inline = string.Empty;

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0)
                continue;

            var match = ActionLine().Match(line);
            if (!match.Success)
                continue;

            var name = match.Groups["name"].Value.ToUpperInvariant();
            if (!ActionNames.Contains(name))
                continue;

            kind = Enum.Parse<WorkspaceActionKind>(name, ignoreCase: true);
            inline = match.Groups["rest"].Value.Trim();
            start = i;
            break;
        }

        if (start < 0)
            return Fail("No ACTION line found. Reply using: ACTION: WRITE followed by PATH and CONTENT.", raw);

        var fields = ReadFields(lines, start + 1);
        var path = Pick(fields, "PATH") ?? (inline.Length > 0 ? CleanPath(inline.Split(' ')[0]) : null);
        var to = Pick(fields, "TO");
        var query = Pick(fields, "QUERY") ?? Pick(fields, "TEXT");
        var summary = Pick(fields, "SUMMARY");
        var content = ReadContent(lines, start + 1, out var hasContent);

        switch (kind)
        {
            case WorkspaceActionKind.Write:
            case WorkspaceActionKind.Append:
                if (string.IsNullOrWhiteSpace(path))
                    return Fail("WRITE/APPEND needs a PATH line.", raw);
                if (!hasContent)
                    return Fail($"The file content was cut off: the {EndMarker} marker is missing. Write a smaller file.", raw);
                return Success(new WorkspaceAction(kind, CleanPath(path), Content: content), raw);

            case WorkspaceActionKind.Move:
                if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(to))
                    return Fail("MOVE needs PATH and TO lines.", raw);
                return Success(new WorkspaceAction(kind, CleanPath(path), To: CleanPath(to)), raw);

            case WorkspaceActionKind.Read:
            case WorkspaceActionKind.Delete:
            case WorkspaceActionKind.Mkdir:
                if (string.IsNullOrWhiteSpace(path))
                    return Fail($"{kind.ToString().ToUpperInvariant()} needs a PATH line.", raw);
                return Success(new WorkspaceAction(kind, CleanPath(path)), raw);

            case WorkspaceActionKind.List:
                return Success(new WorkspaceAction(kind, CleanPath(path ?? ".")), raw);

            case WorkspaceActionKind.Search:
                if (string.IsNullOrWhiteSpace(query))
                    return Fail("SEARCH needs a QUERY line.", raw);
                return Success(new WorkspaceAction(kind, CleanPath(path ?? "."), Query: query), raw);

            case WorkspaceActionKind.Plan:
                var items = ReadPlan(lines, start + 1);
                if (items.Count == 0)
                    return Fail("PLAN needs a FILES section with one file per line.", raw);
                return Success(new WorkspaceAction(kind, Plan: items), raw);

            case WorkspaceActionKind.Done:
                var doneSummary = summary ?? string.Join("\n", lines.Skip(start + 1)).Trim();
                return Success(new WorkspaceAction(kind, Summary: doneSummary), raw);
        }

        return Fail("Unsupported action.", raw);
    }

    private static Dictionary<string, string> ReadFields(string[] lines, int from)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = from; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0)
                continue;
            if (line is EndMarker)
                break;
            // Everything after these markers is file content or plan entries, not fields.
            if (line.Equals("CONTENT:", StringComparison.OrdinalIgnoreCase) ||
                line.Equals("FILES:", StringComparison.OrdinalIgnoreCase))
                break;

            var match = FieldLine().Match(line);
            if (match.Success)
                fields[match.Groups["key"].Value] = match.Groups["value"].Value.Trim();
        }
        return fields;
    }

    private static string? Pick(Dictionary<string, string> fields, string key)
        => fields.TryGetValue(key, out var value) ? value : null;

    private static string ReadContent(string[] lines, int from, out bool hasContent)
    {
        hasContent = false;
        var start = -1;
        for (var i = from; i < lines.Length; i++)
        {
            if (lines[i].Trim().Equals("CONTENT:", StringComparison.OrdinalIgnoreCase))
            {
                start = i + 1;
                break;
            }
        }

        if (start < 0)
            return string.Empty;

        var builder = new StringBuilder();
        for (var i = start; i < lines.Length; i++)
        {
            if (lines[i].Trim() == EndMarker)
            {
                hasContent = true;
                break;
            }
            builder.AppendLine(lines[i]);
        }

        // AppendLine leaves a trailing newline; models do not care about the final one.
        var content = builder.ToString();
        return content.EndsWith('\n') ? content[..^1] : content;
    }

    private static List<WorkspacePlanItem> ReadPlan(string[] lines, int from)
    {
        var items = new List<WorkspacePlanItem>();
        foreach (var rawLine in lines.Skip(from))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.Equals("FILES:", StringComparison.OrdinalIgnoreCase) || line == EndMarker)
                continue;
            if (!line.StartsWith('-') && !line.StartsWith('*'))
                continue;

            var body = line[1..].Trim();
            if (body.Length == 0)
                continue;

            string path;
            string purpose;
            var separator = body.IndexOf('|');
            if (separator < 0)
                separator = body.IndexOf('—');
            if (separator < 0)
                separator = body.IndexOf(" - ", StringComparison.Ordinal);

            if (separator > 0)
            {
                path = body[..separator].Trim();
                purpose = body[(separator + (body[separator] == '—' ? 1 : (body[separator] == '|' ? 1 : 3)))..].Trim();
            }
            else
            {
                path = body;
                purpose = string.Empty;
            }

            path = CleanPath(path);
            if (path.Length > 0)
                items.Add(new WorkspacePlanItem(path, purpose));
        }

        return items;
    }

    private static string CleanPath(string value)
    {
        var path = value.Trim().Trim('`', '"', '\'').Replace('\\', '/');
        while (path.StartsWith("./", StringComparison.Ordinal))
            path = path[2..];
        return path.Trim().TrimEnd('.');
    }

    private static string StripFence(string text)
    {
        if (!text.StartsWith("```", StringComparison.Ordinal))
            return text;

        var firstLineEnd = text.IndexOf('\n');
        if (firstLineEnd < 0)
            return text;

        var body = text[(firstLineEnd + 1)..];
        var close = body.LastIndexOf("```", StringComparison.Ordinal);
        return (close >= 0 ? body[..close] : body).Trim();
    }

    private static WorkspaceParseResult Success(WorkspaceAction action, string? raw)
        => new(action, null, raw ?? string.Empty);

    private static WorkspaceParseResult Fail(string error, string? raw)
        => new(null, error, raw ?? string.Empty);

    [GeneratedRegex(@"^(?:ACTION\s*[:=]\s*)?(?<name>[A-Za-z]+)\b\s*(?<rest>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex ActionLine();

    [GeneratedRegex(@"^(?<key>[A-Za-z_]+)\s*:\s*(?<value>.*)$")]
    private static partial Regex FieldLine();
}
