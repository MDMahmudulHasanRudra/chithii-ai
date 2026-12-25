using System.Text;
using RudraAI.Api.Entities;
using RudraAI.Api.Services;

namespace RudraAI.Api.Tests.Inference;

public sealed class ModelRegistryServiceTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("rudra-models-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Scan_disables_a_deleted_model_and_enables_it_when_it_returns()
    {
        var path = AddFile("small-Q4_K_M.gguf");
        var records = Scan([]);
        Assert.True(records.Single() is { Slug: "small-q4_k_m", Quantization: "Q4_K_M", IsEnabled: true, ContextLength: 40960 });

        File.Delete(path);
        Assert.False(Scan(records).Single().IsEnabled);

        AddFile("small-Q4_K_M.gguf");
        Assert.True(Scan(records).Single().IsEnabled);
    }

    [Fact]
    public void Scan_follows_a_moved_file_but_keeps_two_files_with_the_same_name_apart()
    {
        var first = AddFile("a/model.gguf");
        var records = Scan([]);

        var second = AddFile("b/model.gguf");
        records = Scan(records);
        Assert.Equal([(first, "model"), (second, "model-2")], records.Select(r => (r.FilePath, r.Slug)));

        File.Move(first, Path.Combine(_folder, "model.gguf"));
        records = Scan(records);
        Assert.Equal(2, records.Count);
        Assert.Equal(Path.Combine(_folder, "model.gguf"), records[0].FilePath);
    }

    [Fact]
    public void Scan_skips_what_cannot_be_loaded_on_its_own()
    {
        AddFile("mmproj-model-f16.gguf");
        AddFile("incomplete-00001-of-00002.gguf");
        AddFile("model.gguf.part");
        File.WriteAllText(Path.Combine(_folder, "page.gguf"), "<html>not found</html>");
        File.WriteAllText(Path.Combine(_folder, "empty.gguf"), "");

        Assert.Empty(ModelRegistryService.FindModelFiles(_folder));
    }

    [Fact]
    public void Split_model_is_listed_once_with_its_full_size()
    {
        var parts = Enumerable.Range(1, 3).Select(n => AddFile($"big-0000{n}-of-00003.gguf")).ToList();

        var file = Assert.Single(ModelRegistryService.FindModelFiles(_folder));

        Assert.Equal(parts[0], file.Path);
        Assert.Equal(parts.Sum(p => new FileInfo(p).Length), file.SizeBytes);
    }

    [Fact]
    public void Slugs_stay_unique_and_within_the_column()
    {
        Assert.Equal("a", ModelRegistryService.UniqueSlug("a", new HashSet<string>()));
        Assert.Equal("a-3", ModelRegistryService.UniqueSlug("a", new HashSet<string> { "a", "a-2", "a-4" }));

        var full = new string('x', 100);
        var next = ModelRegistryService.UniqueSlug(full + "yz", new HashSet<string> { full });
        Assert.Equal(100, next.Length);
        Assert.EndsWith("-2", next);
    }

    [Fact]
    public async Task Import_saves_a_valid_model()
    {
        var target = await ModelRegistryService.SaveUploadAsync(new MemoryStream(Gguf()), _folder, "new.gguf", default);

        Assert.Equal(Gguf(), await File.ReadAllBytesAsync(target));
        Assert.Equal([target], Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task Import_leaves_nothing_behind_when_it_is_interrupted_or_not_a_model()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ModelRegistryService.SaveUploadAsync(new BrokenUpload(Gguf()), _folder, "cut.gguf", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ModelRegistryService.SaveUploadAsync(new MemoryStream("text"u8.ToArray()), _folder, "text.gguf", default));

        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task Import_never_replaces_an_existing_file()
    {
        var existing = AddFile("model.gguf");
        var before = await File.ReadAllBytesAsync(existing);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ModelRegistryService.SaveUploadAsync(new MemoryStream([.. Gguf(), 1, 2, 3]), _folder, "model.gguf", default));

        Assert.Contains("already exists", error.Message);
        Assert.Equal(before, await File.ReadAllBytesAsync(existing));
    }

    [Theory]
    [InlineData("readme.txt")]
    [InlineData("mmproj-f16.gguf")]
    [InlineData("big-00002-of-00003.gguf")]
    public async Task Import_refuses_files_that_are_not_a_whole_model(string name)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ModelRegistryService.SaveUploadAsync(new MemoryStream(Gguf()), _folder, name, default));

        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public void Auto_load_starts_with_the_smallest_usable_model()
    {
        var models = new[] { Model("large", 9), Model("gone", 1), Model("small", 2), Model("off", 1, enabled: false) };

        var order = InferenceBootstrapService.Candidates(models, path => path != "gone");

        Assert.Equal(["small", "large"], order.Select(m => m.Slug));
    }

    [Fact]
    public void Auto_load_prefers_the_last_used_model_and_falls_back_to_the_smallest()
    {
        var now = DateTimeOffset.UtcNow;
        var models = new[] { Model("small", 1), Model("large", 9, now), Model("medium", 5, now.AddDays(-1)) };

        var order = InferenceBootstrapService.Candidates(models, _ => true);

        Assert.Equal(["large", "small", "medium"], order.Select(m => m.Slug));
    }

    private static ModelRecord Model(string slug, long size, DateTimeOffset? lastLoaded = null, bool enabled = true) =>
        new() { Slug = slug, FilePath = slug, SizeBytes = size, LastLoadedAt = lastLoaded, IsEnabled = enabled };

    private List<ModelRecord> Scan(List<ModelRecord> known) =>
        [.. known, .. ModelRegistryService.Reconcile(known, ModelRegistryService.FindModelFiles(_folder).OrderBy(f => f.Path))];

    private string AddFile(string name)
    {
        var path = Path.GetFullPath(Path.Combine(_folder, name));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Gguf());
        return path;
    }

    /// <summary>A GGUF header with a string, an array and the context length, and no tensors.</summary>
    private static byte[] Gguf()
    {
        var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);

        void Text(string value)
        {
            writer.Write((ulong)Encoding.UTF8.GetByteCount(value));
            writer.Write(Encoding.UTF8.GetBytes(value));
        }

        writer.Write("GGUF"u8);
        writer.Write(3u);
        writer.Write(0UL);
        writer.Write(3UL);

        Text("general.architecture");
        writer.Write(8u);
        Text("qwen3");

        Text("general.tags");
        writer.Write(9u);
        writer.Write(8u);
        writer.Write(2UL);
        Text("chat");
        Text("en");

        Text("qwen3.context_length");
        writer.Write(4u);
        writer.Write(40960u);

        return buffer.ToArray();
    }

    /// <summary>Delivers its content and then fails, like a dropped connection.</summary>
    private sealed class BrokenUpload(byte[] content) : MemoryStream(content)
    {
        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken ct)
        {
            destination.Write(ToArray());
            throw new IOException("connection lost");
        }
    }
}
