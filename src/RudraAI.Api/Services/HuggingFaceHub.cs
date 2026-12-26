using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace RudraAI.Api.Services;

/// <summary>What a person typed: a repository, perhaps with one file or quantization, or words to search for.</summary>
internal sealed partial record HubQuery(string? Repo, string? File, string? Quantization, string Words)
{
    /// <summary>
    /// Accepts "owner/name", "owner/name:Q4_K_M", a huggingface.co or hf.co address of a model or one
    /// of its files, a command that holds such an address, and anything else as a search.
    /// </summary>
    public static HubQuery Parse(string input)
    {
        var text = input.Trim();
        var match = AddressPattern().Match(text);
        if (!match.Success)
            match = NamePattern().Match(text);

        var repo = match.Success ? $"{match.Groups["owner"].Value}/{match.Groups["name"].Value}" : null;
        if (repo is null || !IsRepo(repo))
            return new HubQuery(null, null, null, text);

        var file = match.Groups["file"].Success ? Uri.UnescapeDataString(match.Groups["file"].Value) : null;
        return new HubQuery(
            repo,
            file is not null && file.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) ? file : null,
            match.Groups["quantization"].Success ? match.Groups["quantization"].Value : null,
            match.Groups["name"].Value);
    }

    /// <summary>True for a name Hugging Face itself allows, which is also safe as a folder name.</summary>
    public static bool IsRepo(string? repo) =>
        repo is not null && RepoPattern().IsMatch(repo) && !repo.Contains("..", StringComparison.Ordinal);

    [GeneratedRegex(@"(?:^|[\s/])(?:huggingface\.co|hf\.co)/(?<owner>[\w.-]+)/(?<name>[\w.-]+)(?:/(?:resolve|blob|tree|raw)/[^/\s?#]+(?:/(?<file>[^\s?#]+))?)?(?::(?<quantization>[\w.-]+))?", RegexOptions.IgnoreCase)]
    private static partial Regex AddressPattern();

    [GeneratedRegex(@"^(?<owner>[\w.-]+)/(?<name>[\w.-]+)(?::(?<quantization>[\w.-]+))?$")]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,95}/[A-Za-z0-9][A-Za-z0-9._-]{0,95}$")]
    private static partial Regex RepoPattern();
}

/// <summary>One file of a repository, with the checksum Hugging Face publishes for it.</summary>
public sealed record HubPart(string Path, long SizeBytes, string? Sha256);

/// <summary>A model that can be downloaded. Large ones are split into several parts.</summary>
public sealed record HubModelFile(string Name, string? Quantization, long SizeBytes, IReadOnlyList<HubPart> Parts);

public sealed record HubRepo(string Id, long Downloads, bool NeedsPermission);

/// <summary>A problem with Hugging Face, in words for the console.</summary>
public sealed class HubException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Reads the public part of the Hugging Face API. Nothing about this installation is sent.</summary>
public sealed class HuggingFaceHub(IHttpClientFactory clients)
{
    public const string ClientName = "huggingface";
    private const int MaxResults = 10;
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(20);

    // Best first: 4 bits is the usual balance of quality, memory and speed on a normal processor.
    private static readonly string[] Preferred = ["Q4_K_M", "Q4_0", "Q4_K_S", "IQ4_XS", "Q5_K_M", "Q5_K_S", "Q6_K", "Q8_0", "Q3_K_M"];

    public Task<IReadOnlyList<HubRepo>> SearchAsync(string words, CancellationToken ct) =>
        ListAsync($"search={Uri.EscapeDataString(words)}&filter=gguf", ct);

    /// <summary>Uploads in GGUF form of a model that was published in another format.</summary>
    public Task<IReadOnlyList<HubRepo>> GgufVersionsAsync(string repo, CancellationToken ct) =>
        ListAsync($"filter={Uri.EscapeDataString($"base_model:quantized:{repo},gguf")}", ct);

    /// <summary>The models in one repository, smallest first. Null when the repository does not exist.</summary>
    public async Task<IReadOnlyList<HubModelFile>?> FilesAsync(string repo, CancellationToken ct)
    {
        var entries = await GetAsync<List<TreeEntry>>($"api/models/{repo}/tree/main?recursive=true", ct);
        return entries is null ? null : ToModels(entries);
    }

    public static string FileUrl(string repo, string path) =>
        $"{repo}/resolve/main/{string.Join('/', path.Split('/').Select(Uri.EscapeDataString))}";

    /// <summary>The file to suggest: the best known quantization that fits in memory.</summary>
    internal static HubModelFile? Recommend(IReadOnlyList<HubModelFile> files, long memoryBytes)
    {
        var fitting = files.Where(f => f.SizeBytes * 1.2 < memoryBytes).ToList();
        return Preferred
            .Select(q => fitting.FirstOrDefault(f => string.Equals(f.Quantization, q, StringComparison.OrdinalIgnoreCase)))
            .FirstOrDefault(f => f is not null) ?? (files.Count == 1 ? fitting.FirstOrDefault() : null);
    }

    internal static IReadOnlyList<HubModelFile> ToModels(IEnumerable<TreeEntry> entries)
    {
        var files = entries
            .Where(e => e.Type == "file" && e.Path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) && !ModelRegistryService.IsAddOn(e.Path))
            .Select(e => new HubPart(e.Path, e.Size, e.Lfs?.Oid))
            .ToList();

        return files
            .GroupBy(f => ModelRegistryService.SplitStem(f.Path) ?? f.Path)
            .Select(group => group.OrderBy(p => p.Path, StringComparer.Ordinal).ToList())
            .Where(ModelRegistryService.HasAllParts)
            .Select(parts => new HubModelFile(
                parts[0].Path,
                ModelRegistryService.ParseQuantization(parts[0].Path.Split('/')[^1]),
                parts.Sum(p => p.SizeBytes),
                parts))
            .OrderBy(m => m.SizeBytes)
            .ToList();
    }

    private async Task<IReadOnlyList<HubRepo>> ListAsync(string filter, CancellationToken ct)
    {
        var found = await GetAsync<List<RepoEntry>>(
            $"api/models?{filter}&sort=downloads&limit={MaxResults}&expand[]=downloads&expand[]=gated", ct);

        return (found ?? [])
            .Where(r => HubQuery.IsRepo(r.Id))
            // "gated" is false, or the kind of permission that is needed.
            .Select(r => new HubRepo(r.Id, r.Downloads, r.Gated.ValueKind is JsonValueKind.String or JsonValueKind.True))
            .ToList();
    }

    private async Task<T?> GetAsync<T>(string path, CancellationToken ct) where T : class
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(AnswerTimeout);
        try
        {
            using var response = await clients.CreateClient(ClientName).GetAsync(path, timeout.Token);

            // Hugging Face also answers 401 for a repository that does not exist.
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return null;

            if (!response.IsSuccessStatusCode)
                throw new HubException(response.StatusCode == HttpStatusCode.TooManyRequests
                    ? "Hugging Face is limiting requests now. Try again in a few minutes."
                    : $"Hugging Face did not answer correctly ({(int)response.StatusCode}). Try again later.");

            return await response.Content.ReadFromJsonAsync<T>(timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException
                                   || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new HubException("This server cannot reach Hugging Face. Check its internet connection and try again.", ex);
        }
    }

    internal sealed record TreeEntry(string Type, string Path, long Size, LfsEntry? Lfs);

    internal sealed record LfsEntry(string? Oid);

    private sealed record RepoEntry(string Id, long Downloads, [property: JsonPropertyName("gated")] JsonElement Gated);
}
