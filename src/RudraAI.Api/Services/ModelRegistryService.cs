using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RudraAI.Api.Data;
using RudraAI.Api.Entities;
using RudraAI.Api.Options;

namespace RudraAI.Api.Services;

/// <summary>A model on disk that llama-server can open. SizeBytes covers all parts of a split model.</summary>
internal sealed record ModelFile(string Path, long SizeBytes, int? ContextLength);

/// <summary>Discovers GGUF files under the models directory and keeps the DB registry in sync.</summary>
public sealed partial class ModelRegistryService(RudraDbContext db, IOptions<InferenceOptions> options)
{
    private const int MaxSlugLength = 100;

    private readonly InferenceOptions _options = options.Value;

    public async Task<IReadOnlyList<ModelRecord>> ScanAsync(CancellationToken ct)
    {
        var known = await db.Models.ToListAsync(ct);
        db.Models.AddRange(Reconcile(known, FindModelFiles(_options.ModelsDirectory)));
        await db.SaveChangesAsync(ct);

        return await db.Models.AsNoTracking().OrderBy(m => m.DisplayName).ToListAsync(ct);
    }

    public async Task<ModelRecord> ImportAsync(Stream stream, string fileName, CancellationToken ct)
    {
        var target = await SaveUploadAsync(stream, _options.ModelsDirectory, fileName, ct);

        // The file is in place now, so register it even if the browser has gone away.
        return await RegisterAsync(target);
    }

    /// <summary>Adds a file that is already in the models folder to the list.</summary>
    public async Task<ModelRecord> RegisterAsync(string path)
    {
        var file = ReadModelFile(path) ?? throw new InvalidOperationException("The new model file could not be read.");
        var records = await db.Models.ToListAsync(CancellationToken.None);
        var record = Register(records, file);
        if (db.Entry(record).State == EntityState.Detached)
            db.Models.Add(record);

        await db.SaveChangesAsync(CancellationToken.None);
        return record;
    }

    /// <summary>Removes a model from the list and its files from the disk.</summary>
    public async Task DeleteAsync(ModelRecord model)
    {
        DeleteFiles(_options.ModelsDirectory, model.FilePath);
        db.Models.Remove(model);
        await db.SaveChangesAsync(CancellationToken.None);
    }

    /// <summary>Deletes all parts of a model, and the folders this leaves empty. Never touches anything outside the models folder.</summary>
    internal static void DeleteFiles(string modelsDirectory, string path)
    {
        var root = Path.GetFullPath(modelsDirectory);
        var file = Path.GetFullPath(path);
        bool Inside(string candidate) => candidate.StartsWith(root + Path.DirectorySeparatorChar, PathComparison);

        if (!File.Exists(file))
            return;
        if (!Inside(file))
            throw new InvalidOperationException("This file is outside the models folder, so it was not deleted.");

        try
        {
            var stem = SplitStem(file);
            var parts = stem is null
                ? [file]
                : Directory.GetFiles(Path.GetDirectoryName(file)!, "*.gguf").Where(p => string.Equals(SplitStem(p), stem, PathComparison)).ToArray();
            foreach (var part in parts)
                File.Delete(part);

            for (var folder = Path.GetDirectoryName(file)!; Inside(folder) && !Directory.EnumerateFileSystemEntries(folder).Any(); folder = Path.GetDirectoryName(folder)!)
                Directory.Delete(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("The model file could not be deleted. It may still be in use.", ex);
        }
    }

    /// <summary>The name all parts of a split model share, or null for a model in one file.</summary>
    internal static string? SplitStem(string path)
    {
        var match = SplitPartPattern().Match(path);
        return match.Success ? $"{match.Groups["stem"].Value}-of-{match.Groups["total"].Value}" : null;
    }

    /// <summary>True for a model in one file, and for a split model with every part present.</summary>
    internal static bool HasAllParts(IReadOnlyCollection<HubPart> parts)
    {
        var match = SplitPartPattern().Match(parts.First().Path);
        return !match.Success || parts.Count == int.Parse(match.Groups["total"].Value);
    }

    /// <summary>Files that belong to a model but cannot answer on their own: image readers and speed-up helpers.</summary>
    internal static bool IsAddOn(string path)
    {
        var name = FileNameOf(path);
        return name.Contains("mmproj", StringComparison.OrdinalIgnoreCase)
               || name.StartsWith("mtp-", StringComparison.OrdinalIgnoreCase)
               || name.Contains("imatrix", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Matches the files found on disk with the known records and returns the new ones. A record
    /// whose file is gone is kept but disabled, and enabled again when the file returns.
    /// </summary>
    internal static List<ModelRecord> Reconcile(IReadOnlyCollection<ModelRecord> known, IEnumerable<ModelFile> files)
    {
        var records = known.ToList();
        var found = files.Select(file => Register(records, file)).ToHashSet();

        foreach (var record in records.Where(r => !found.Contains(r)))
            record.IsEnabled = ReadModelFile(record.FilePath) is not null;

        return records.Skip(known.Count).ToList();
    }

    /// <summary>Updates the record of this file, or appends a new one to the list.</summary>
    private static ModelRecord Register(List<ModelRecord> records, ModelFile file)
    {
        var name = FileNameOf(file.Path);
        var slug = SlugFromFile(name);

        // Same name, other folder: the file was moved, unless the first one is still there.
        var record = records.FirstOrDefault(m => string.Equals(m.FilePath, file.Path, PathComparison))
                     ?? records.FirstOrDefault(m => SlugFromFile(FileNameOf(m.FilePath)) == slug && !File.Exists(m.FilePath));

        if (record is null)
        {
            record = new ModelRecord { Slug = UniqueSlug(slug, records.Select(m => m.Slug).ToHashSet()) };
            records.Add(record);
        }

        record.FilePath = file.Path;
        record.SizeBytes = file.SizeBytes;
        record.DisplayName = Path.GetFileNameWithoutExtension(name);
        record.Quantization = ParseQuantization(name) ?? record.Quantization;
        record.ContextLength = file.ContextLength ?? record.ContextLength;
        record.IsEnabled = true;
        return record;
    }

    internal static IReadOnlyList<ModelFile> FindModelFiles(string directory)
    {
        if (!Directory.Exists(directory))
            return [];

        var everything = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MatchCasing = MatchCasing.CaseInsensitive,
            AttributesToSkip = FileAttributes.None
        };

        return Directory.EnumerateFiles(directory, "*.gguf", everything)
            .Select(ReadModelFile)
            .OfType<ModelFile>()
            .ToList();
    }

    /// <summary>
    /// Returns null for anything that cannot be loaded on its own: missing or broken files,
    /// add-ons (mmproj, mtp), the later parts of a split model, and split models with parts missing.
    /// </summary>
    internal static ModelFile? ReadModelFile(string path)
    {
        if (!File.Exists(path) || IsAddOn(path))
            return null;

        var size = new FileInfo(path).Length;
        var split = SplitPartPattern().Match(path);
        if (split.Success)
        {
            if (int.Parse(split.Groups["part"].Value) != 1)
                return null;

            for (var part = 2; part <= int.Parse(split.Groups["total"].Value); part++)
            {
                var other = new FileInfo($"{split.Groups["stem"].Value}-{part:D5}-of-{split.Groups["total"].Value}{split.Groups["extension"].Value}");
                if (!other.Exists)
                    return null;

                size += other.Length;
            }
        }

        return GgufHeader.TryRead(path, out var contextLength) ? new ModelFile(path, size, contextLength) : null;
    }

    /// <summary>
    /// Copies an upload next to its final name and moves it there only when it is complete and
    /// valid, so an interrupted import never looks like a model. Existing files are not replaced.
    /// </summary>
    internal static async Task<string> SaveUploadAsync(Stream upload, string directory, string fileName, CancellationToken ct)
    {
        var name = FileNameOf(fileName);
        if (!name.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidOperationException("Only .gguf files can be imported.");

        if (IsAddOn(name) || SplitPartPattern().IsMatch(name))
            throw new InvalidOperationException("This file is only one part of a model. Copy all its files into the models folder and rescan.");

        var target = Path.Combine(directory, name);
        var alreadyExists = $"A model file named {name} already exists.";
        if (File.Exists(target))
            throw new InvalidOperationException(alreadyExists);

        var partial = target + ".importing";
        FileStream file;
        try
        {
            Directory.CreateDirectory(directory);
            file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"{name} could not be saved. Check that the models folder is writable and that this file is not being imported already.", ex);
        }

        try
        {
            await using (file)
            {
                await upload.CopyToAsync(file, ct);
            }

            if (!GgufHeader.TryRead(partial, out _))
                throw new InvalidOperationException("This is not a valid GGUF model file.");

            File.Move(partial, target);
            return target;
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException(
                File.Exists(target) ? alreadyExists : $"{name} could not be saved. Check the free disk space.", ex);
        }
        finally
        {
            File.Delete(partial);
        }
    }

    /// <summary>Adds -2, -3, ... until the slug is free, and keeps it within the column length.</summary>
    internal static string UniqueSlug(string slug, IReadOnlySet<string> taken)
    {
        var candidate = slug[..Math.Min(slug.Length, MaxSlugLength)];
        for (var number = 2; taken.Contains(candidate); number++)
        {
            var suffix = $"-{number}";
            candidate = slug[..Math.Min(slug.Length, MaxSlugLength - suffix.Length)] + suffix;
        }

        return candidate;
    }

    public static string SlugFromFile(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();
        var slug = NonSlugChars().Replace(stem, "-").Trim('-');
        return string.IsNullOrEmpty(slug) ? Guid.NewGuid().ToString("n")[..8] : slug;
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    // Splits on both separators: the same database is used from Windows and from the Linux container.
    private static string FileNameOf(string path) => path.Split('/', '\\')[^1];

    internal static string? ParseQuantization(string fileName)
    {
        var match = QuantizationPattern().Match(fileName);
        return match.Success ? match.Value.ToUpperInvariant() : null;
    }

    [GeneratedRegex(@"(?i)(IQ\d+_[A-Z0-9_]+|Q\d+_K(_[SML])?|Q\d+_\d+|BF16|F16|F32)")]
    private static partial Regex QuantizationPattern();

    [GeneratedRegex(@"[^a-z0-9._-]+")]
    private static partial Regex NonSlugChars();

    [GeneratedRegex(@"^(?<stem>.+)-(?<part>\d{5})-of-(?<total>\d{5})(?<extension>\.gguf)$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SplitPartPattern();
}

/// <summary>Reads the start of a GGUF file: enough to tell a model from anything else, and its trained context length.</summary>
internal static class GgufHeader
{
    private const uint TypeUInt32 = 4;
    private const uint TypeString = 8;
    private const uint TypeArray = 9;
    private const int LongestString = 64 * 1024;

    public static bool TryRead(string path, out int? contextLength)
    {
        contextLength = null;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new BinaryReader(file);
            if (!reader.ReadBytes(4).AsSpan().SequenceEqual("GGUF"u8))
                return false;

            contextLength = FindContextLength(reader);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// The value sits among the first few dozen entries, before the large tokenizer tables.
    /// Returns null, without reading on, at anything unexpected. A file that ends inside this
    /// part is broken, and the end-of-file error tells TryRead so.
    /// </summary>
    private static int? FindContextLength(BinaryReader reader)
    {
        if (reader.ReadUInt32() is not (2 or 3))
            return null;

        reader.ReadUInt64(); // number of tensors
        var entries = Math.Min(reader.ReadUInt64(), 100);
        for (var i = 0UL; i < entries; i++)
        {
            if (ReadString(reader) is not { } key)
                return null;

            var type = reader.ReadUInt32();
            if (type == TypeUInt32 && key.EndsWith(".context_length", StringComparison.Ordinal))
                return reader.ReadUInt32() is var length and > 0 and <= int.MaxValue ? (int)length : null;

            if (!Skip(reader, type))
                return null;
        }

        return null;
    }

    private static bool Skip(BinaryReader reader, uint type)
    {
        if (type == TypeString)
            return ReadString(reader) is not null;

        if (type != TypeArray)
            return SizeOf(type) is > 0 and var size && reader.ReadBytes(size).Length == size;

        var itemType = reader.ReadUInt32();
        var count = reader.ReadUInt64();
        if (itemType == TypeArray || count > 1000)
            return false;

        for (var i = 0UL; i < count; i++)
        {
            if (!Skip(reader, itemType))
                return false;
        }

        return true;
    }

    private static string? ReadString(BinaryReader reader)
    {
        var length = reader.ReadUInt64();
        return length <= LongestString ? System.Text.Encoding.UTF8.GetString(reader.ReadBytes((int)length)) : null;
    }

    private static int SizeOf(uint type) => type switch
    {
        0 or 1 or 7 => 1,
        2 or 3 => 2,
        4 or 5 or 6 => 4,
        10 or 11 or 12 => 8,
        _ => 0
    };
}
