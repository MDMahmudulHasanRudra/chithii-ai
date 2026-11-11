using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RudraAI.Api.Data;
using RudraAI.Api.Entities;
using RudraAI.Api.Options;

namespace RudraAI.Api.Services;

/// <summary>Discovers GGUF files under the models directory and keeps the DB registry in sync.</summary>
public sealed partial class ModelRegistryService(RudraDbContext db, IOptions<InferenceOptions> options)
{
    private readonly InferenceOptions _options = options.Value;

    public async Task<IReadOnlyList<ModelRecord>> ScanAsync(CancellationToken ct)
    {
        var directory = _options.ModelsDirectory;
        if (Directory.Exists(directory))
        {
            var existing = await db.Models.ToListAsync(ct);

            foreach (var path in Directory.EnumerateFiles(directory, "*.gguf", SearchOption.AllDirectories))
            {
                var file = new FileInfo(path);
                var record = existing.FirstOrDefault(m => string.Equals(m.FilePath, path, StringComparison.OrdinalIgnoreCase))
                             ?? existing.FirstOrDefault(m => m.Slug == SlugFromFile(file.Name));

                if (record is null)
                {
                    record = new ModelRecord
                    {
                        Slug = SlugFromFile(file.Name),
                        DisplayName = Path.GetFileNameWithoutExtension(file.Name),
                        FilePath = path
                    };

                    if (existing.Any(m => m.Slug == record.Slug))
                        record.Slug = $"{record.Slug}-{existing.Count(m => m.Slug.StartsWith(record.Slug)) + 1}";

                    db.Models.Add(record);
                    existing.Add(record);
                }

                record.FilePath = path;
                record.SizeBytes = file.Length;
                record.DisplayName = Path.GetFileNameWithoutExtension(file.Name);
                record.Quantization = ParseQuantization(file.Name) ?? record.Quantization;
            }
        }

        await db.SaveChangesAsync(ct);
        return await db.Models.AsNoTracking().OrderBy(m => m.DisplayName).ToListAsync(ct);
    }

    public async Task<ModelRecord> ImportAsync(Stream stream, string fileName, CancellationToken ct)
    {
        var safeName = Path.GetFileName(fileName);
        if (!safeName.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only .gguf files can be imported.");

        Directory.CreateDirectory(_options.ModelsDirectory);
        var target = Path.Combine(_options.ModelsDirectory, safeName);

        await using (var file = File.Create(target))
        {
            await stream.CopyToAsync(file, ct);
        }

        var record = await db.Models.FirstOrDefaultAsync(m => m.FilePath == target, ct);
        if (record is null)
        {
            record = new ModelRecord
            {
                Slug = SlugFromFile(safeName),
                DisplayName = Path.GetFileNameWithoutExtension(safeName),
                FilePath = target
            };
            db.Models.Add(record);
        }

        record.SizeBytes = new FileInfo(target).Length;
        record.Quantization = ParseQuantization(safeName) ?? record.Quantization;
        await db.SaveChangesAsync(ct);
        return record;
    }

    public static string SlugFromFile(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();
        var slug = NonSlugChars().Replace(stem, "-").Trim('-');
        return string.IsNullOrEmpty(slug) ? Guid.NewGuid().ToString("n")[..8] : slug;
    }

    private static string? ParseQuantization(string fileName)
    {
        var match = QuantizationPattern().Match(fileName);
        return match.Success ? match.Value.ToUpperInvariant() : null;
    }

    [GeneratedRegex(@"(?i)(IQ\d+_[A-Z0-9_]+|Q\d+_K(_[SML])?|Q\d+_\d+|BF16|F16|F32)")]
    private static partial Regex QuantizationPattern();

    [GeneratedRegex(@"[^a-z0-9._-]+")]
    private static partial Regex NonSlugChars();
}
