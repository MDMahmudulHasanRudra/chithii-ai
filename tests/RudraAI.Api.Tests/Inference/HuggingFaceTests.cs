using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using RudraAI.Api.Options;
using RudraAI.Api.Services;

namespace RudraAI.Api.Tests.Inference;

public sealed class HuggingFaceTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("rudra-hub-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("Qwen/Qwen3.5-4B", "Qwen/Qwen3.5-4B", null, null)]
    [InlineData("  unsloth/Qwen3.5-4B-GGUF:Q4_K_M ", "unsloth/Qwen3.5-4B-GGUF", null, "Q4_K_M")]
    [InlineData("https://huggingface.co/unsloth/Qwen3.5-4B-GGUF", "unsloth/Qwen3.5-4B-GGUF", null, null)]
    [InlineData("https://huggingface.co/unsloth/Qwen3.5-4B-GGUF/tree/main", "unsloth/Qwen3.5-4B-GGUF", null, null)]
    [InlineData("https://huggingface.co/a/b/blob/main/sub/m%20x-Q4_0.gguf?download=true", "a/b", "sub/m x-Q4_0.gguf", null)]
    [InlineData("ollama run hf.co/a/b:Q8_0", "a/b", null, "Q8_0")]
    [InlineData("qwen 4b", null, null, null)]
    [InlineData("../../etc/passwd", null, null, null)]
    [InlineData("a/..", null, null, null)]
    [InlineData("https://example.com/a/b", null, null, null)]
    public void Reads_names_addresses_and_searches(string input, string? repo, string? file, string? quantization)
    {
        var query = HubQuery.Parse(input);

        Assert.Equal((repo, file, quantization), (query.Repo, query.File, query.Quantization));
    }

    [Fact]
    public void Lists_whole_models_only_and_joins_split_ones()
    {
        var models = HuggingFaceHub.ToModels([
            Entry("m-Q8_0.gguf", 80), Entry("m-Q4_K_M.gguf", 40), Entry("README.md", 1), Entry("mmproj-F16.gguf", 5),
            Entry("MTP/mtp-m-Q4_0.gguf", 2), Entry("big/m-F16-00001-of-00002.gguf", 100), Entry("big/m-F16-00002-of-00002.gguf", 60),
            Entry("broken-00001-of-00003.gguf", 10)]);

        Assert.Equal([("m-Q4_K_M.gguf", 40L, 1), ("m-Q8_0.gguf", 80L, 1), ("big/m-F16-00001-of-00002.gguf", 160L, 2)],
            models.Select(m => (m.Name, m.SizeBytes, m.Parts.Count)));
    }

    [Fact]
    public void Recommends_the_usual_quantization_that_fits_in_memory()
    {
        var models = HuggingFaceHub.ToModels([Entry("m-Q8_0.gguf", 80), Entry("m-Q4_K_M.gguf", 40), Entry("m-Q3_K_M.gguf", 30), Entry("m-Q2_K.gguf", 20)]);

        Assert.Equal("m-Q4_K_M.gguf", HuggingFaceHub.Recommend(models, 1000)?.Name);
        Assert.Equal("m-Q3_K_M.gguf", HuggingFaceHub.Recommend(models, 40)?.Name);
        Assert.Null(HuggingFaceHub.Recommend(models, 10));
    }

    [Fact]
    public async Task A_missing_repository_is_not_an_error_but_an_unreachable_site_is()
    {
        var site = new FakeSite(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        Assert.Null(await new HuggingFaceHub(site).FilesAsync("a/b", default));

        var offline = new FakeSite(_ => throw new HttpRequestException("no route"));
        var error = await Assert.ThrowsAsync<HubException>(() => new HuggingFaceHub(offline).FilesAsync("a/b", default));
        Assert.Contains("cannot reach Hugging Face", error.Message);
    }

    [Fact]
    public async Task A_broken_connection_goes_on_where_it_stopped()
    {
        var site = new ModelSite(Model()) { CutAfter = 1000 };
        var downloader = Downloader(site);

        await downloader.StartAsync("a/b", "m-Q4_0.gguf", loadWhenReady: false, default);
        await downloader.WhenFinishedAsync();

        // The file is complete; only adding it to the list needs the database, which this test has not.
        Assert.Equal(Model(), await File.ReadAllBytesAsync(Path.Combine(_folder, "a", "b", "m-Q4_0.gguf")));
        Assert.True(site.Ranges.Count > 2);
        Assert.Equal([null, 1000L, 2000L], site.Ranges.Take(3));
        Assert.Empty(Directory.GetFiles(_folder, "*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_new_start_continues_the_partial_file()
    {
        var site = new ModelSite(Model());
        AddPartial(site, Model()[..1500]);

        var downloader = Downloader(site);
        await downloader.StartAsync("a/b", "m-Q4_0.gguf", loadWhenReady: false, default);
        await downloader.WhenFinishedAsync();

        Assert.Equal([1500L], site.Ranges);
        Assert.Equal(Model(), await File.ReadAllBytesAsync(Path.Combine(_folder, "a", "b", "m-Q4_0.gguf")));
    }

    [Fact]
    public async Task A_damaged_file_is_removed_and_reported()
    {
        var site = new ModelSite(Model());
        AddPartial(site, new byte[1500]);

        var downloader = Downloader(site);
        await downloader.StartAsync("a/b", "m-Q4_0.gguf", loadWhenReady: false, default);
        await downloader.WhenFinishedAsync();

        Assert.Equal(ModelDownloadStatus.Failed, downloader.Status!.State);
        Assert.Contains("did not arrive correctly", downloader.Status.Error);
        Assert.Empty(Directory.GetFiles(_folder, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Cancel_stops_at_once_and_removes_the_partial_file()
    {
        var site = new ModelSite(Model()) { HangAfter = 1000 };
        var downloader = Downloader(site);
        await downloader.StartAsync("a/b", "m-Q4_0.gguf", loadWhenReady: false, default);
        while (downloader.Status!.ReceivedBytes < 1000)
            await Task.Delay(10);

        var second = await Assert.ThrowsAsync<InvalidOperationException>(() => downloader.StartAsync("a/b", "m-Q4_0.gguf", false, default));
        Assert.Contains("Another model is downloading", second.Message);

        await downloader.CancelAsync();

        Assert.Equal(ModelDownloadStatus.Cancelled, downloader.Status!.State);
        Assert.Empty(Directory.GetFiles(_folder, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Refuses_a_full_disk_an_unknown_file_and_a_bad_name()
    {
        var downloader = Downloader(new ModelSite(Model()));

        Assert.Contains("not found", (await Refused("a/b", "other.gguf")).Message);
        Assert.Contains("not a model name", (await Refused("../b", "m-Q4_0.gguf")).Message);

        downloader.FreeSpace = _ => 1000;
        Assert.Contains("Not enough disk space", (await Refused("a/b", "m-Q4_0.gguf")).Message);
        Assert.Null(downloader.Status);

        Task<InvalidOperationException> Refused(string repo, string file) =>
            Assert.ThrowsAsync<InvalidOperationException>(() => downloader.StartAsync(repo, file, false, default));
    }

    [Fact]
    public async Task A_model_that_needs_permission_is_explained()
    {
        var site = new ModelSite(Model()) { Refuse = true };
        var downloader = Downloader(site);

        await downloader.StartAsync("a/b", "m-Q4_0.gguf", loadWhenReady: false, default);
        await downloader.WhenFinishedAsync();

        Assert.Contains("ask for permission", downloader.Status!.Error);
    }

    [Fact]
    public void Deleting_a_model_removes_all_its_parts_and_empty_folders_only()
    {
        var folder = Path.Combine(_folder, "a", "b");
        Directory.CreateDirectory(folder);
        foreach (var name in new[] { "m-00001-of-00002.gguf", "m-00002-of-00002.gguf" })
            File.WriteAllBytes(Path.Combine(folder, name), Model());
        var other = Path.Combine(_folder, "a", "keep.gguf");
        File.WriteAllBytes(other, Model());

        ModelRegistryService.DeleteFiles(_folder, Path.Combine(folder, "m-00001-of-00002.gguf"));

        Assert.False(Directory.Exists(folder));
        Assert.True(File.Exists(other));
        Assert.Throws<InvalidOperationException>(() => ModelRegistryService.DeleteFiles(Path.Combine(_folder, "elsewhere"), other));
        Assert.True(File.Exists(other));
    }

    [Theory]
    [InlineData(8, "siblings\t: 8\ncpu cores\t: 4\n", 4)] // a laptop: two threads for each core
    [InlineData(6, "siblings\t: 1\ncpu cores\t: 1\n", 6)] // a virtual server limited to 6 of its 8 cores
    [InlineData(8, null, 4)]
    [InlineData(1, null, 1)]
    public void Automatic_threads_use_one_for_each_real_core(int usable, string? cpuInfo, int expected) =>
        Assert.Equal(expected, ProcessorInfo.BestThreads(usable, cpuInfo));

    private ModelDownloader Downloader(FakeSite site)
    {
        var options = Microsoft.Extensions.Options.Options.Create(new InferenceOptions { ModelsDirectory = _folder });
        return new ModelDownloader(new HuggingFaceHub(site), site, new NoDatabase(), null!, options, new Lifetime(),
            NullLogger<ModelDownloader>.Instance)
        {
            FreeSpace = _ => long.MaxValue / 2,
            RetryDelay = _ => TimeSpan.Zero
        };
    }

    private void AddPartial(ModelSite site, byte[] content)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "a", "b")).FullName;
        File.WriteAllBytes(Path.Combine(folder, $"m-Q4_0.gguf.{site.Sha256[..12]}.part"), content);
    }

    private static HuggingFaceHub.TreeEntry Entry(string path, long size) => new("file", path, size, null);

    /// <summary>The smallest thing the header check accepts, followed by numbered bytes.</summary>
    private static byte[] Model()
    {
        var content = Enumerable.Range(0, 4000).Select(i => (byte)(i % 251)).ToArray();
        "GGUF"u8.CopyTo(content);
        BitConverter.GetBytes(3u).CopyTo(content, 4);
        new byte[16].CopyTo(content, 8);
        return content;
    }

    private class FakeSite(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false) { BaseAddress = new Uri("https://hub.test/") };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(answer(request));
    }

    /// <summary>Serves one model, with byte ranges, and can break off, hang or refuse.</summary>
    private sealed class ModelSite(byte[] model) : FakeSite(null!)
    {
        public string Sha256 { get; } = Convert.ToHexStringLower(SHA256.HashData(model));
        public List<long?> Ranges { get; } = [];
        public int? CutAfter { get; init; }
        public int? HangAfter { get; init; }
        public bool Refuse { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath.StartsWith("/api/"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        $$$"""[{"type":"file","path":"m-Q4_0.gguf","size":{{{model.Length}}},"lfs":{"oid":"{{{Sha256}}}"}}]""",
                        Encoding.UTF8, "application/json")
                });

            Assert.Equal("/a/b/resolve/main/m-Q4_0.gguf", request.RequestUri.AbsolutePath);
            if (Refuse)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));

            var from = request.Headers.Range?.Ranges.Single().From;
            Ranges.Add(from);
            var body = new LimitedStream(model[(int)(from ?? 0)..], CutAfter, HangAfter);
            return Task.FromResult(new HttpResponseMessage(from is null ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
            {
                Content = new StreamContent(body) { Headers = { ContentType = new MediaTypeHeaderValue("application/octet-stream") } }
            });
        }
    }

    private sealed class LimitedStream(byte[] content, int? cutAfter, int? hangAfter) : MemoryStream(content)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            var limit = cutAfter ?? hangAfter ?? int.MaxValue;
            if (Position >= limit && Position < Length)
            {
                if (cutAfter is not null)
                    throw new HttpIOException(HttpRequestError.ResponseEnded);
                await Task.Delay(Timeout.Infinite, ct);
            }

            return await base.ReadAsync(buffer[..(int)Math.Min(buffer.Length, limit - Math.Min(Position, limit - 1))], ct);
        }
    }

    private sealed class NoDatabase : Microsoft.Extensions.DependencyInjection.IServiceScopeFactory
    {
        public Microsoft.Extensions.DependencyInjection.IServiceScope CreateScope() => throw new InvalidOperationException("no database in this test");
    }

    private sealed class Lifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => default;
        public CancellationToken ApplicationStopping => default;
        public CancellationToken ApplicationStopped => default;
        public void StopApplication() { }
    }
}
