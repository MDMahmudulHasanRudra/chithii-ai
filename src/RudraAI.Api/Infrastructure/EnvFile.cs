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
            var value = line[(separator + 1)..].Trim().Trim('"');
            values[key] = value;
        }

        return values;
    }
}
