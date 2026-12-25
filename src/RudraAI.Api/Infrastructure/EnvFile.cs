namespace RudraAI.Api.Infrastructure;

/// <summary>
/// Minimal reader for a key=value .env file, so the repo root .env stays the single
/// source of truth for local secrets (shared with docker-compose later on).
/// Double underscores are normalised to ':' so .NET configuration conventions apply.
/// </summary>
public static class EnvFile
{
    public static IDictionary<string, string?> Load(string path)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path))
            return values;

        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;

            var separator = line.IndexOf('=');
            if (separator <= 0)
                continue;

            var key = line[..separator].Trim().Replace("__", ":");
            values[key] = Unquote(line[(separator + 1)..].Trim());
        }

        return values;
    }

    /// <summary>
    /// Removes one matching pair of quotes around the whole value, as docker compose does.
    /// Quotes inside it stay, for example in `Host=db;Password="a;b"`.
    /// </summary>
    private static string Unquote(string value) =>
        value.Length >= 2 && value[0] is '"' or '\'' && value[^1] == value[0] ? value[1..^1] : value;
}
