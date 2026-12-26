using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using RudraAI.Api.Data;
using RudraAI.Api.Entities;
using RudraAI.Api.Options;

namespace RudraAI.Api.Services;

/// <param name="State">downloading, checking, loading, done, failed or cancelled.</param>
/// <param name="BytesPerSecond">Average speed of this run, or null while it is too early to tell.</param>
public sealed record ModelDownloadStatus(
    string Repo,
    string File,
    string State,
    long ReceivedBytes,
    long TotalBytes,
    double? BytesPerSecond,
    string? Error,
    Guid? ModelId)
{
    public bool Active => State is Downloading or Checking or Loading;

    public const string Downloading = "downloading";
    public const string Checking = "checking";
    public const string Loading = "loading";
    public const string Done = "done";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";
}

/// <summary>
/// Downloads one model at a time from Hugging Face into the models folder. It runs on the server, so
/// the browser can be closed. A download that broke off goes on where it stopped when it is started again.
/// </summary>
public sealed class ModelDownloader(
    HuggingFaceHub hub,
    IHttpClientFactory clients,
    IServiceScopeFactory scopes,
    LlamaServerManager manager,
    IOptions<InferenceOptions> options,
    IHostApplicationLifetime lifetime,
    ILogger<ModelDownloader> logger)
{
    /// <summary>Left free on the disk, for the database and the logs.</summary>
    private const long DiskReserve = 2L * 1024 * 1024 * 1024;
    private const int MaxFailuresInARow = 6;

    private readonly Lock _sync = new();
    private ModelDownloadStatus? _status;
    private CancellationTokenSource? _cancel;
    private Task _run = Task.CompletedTask;
    private long _received;
    private Stopwatch _clock = new();
    private long _receivedAtStart;

    /// <summary>Replaced in tests.</summary>
    internal Func<string, long> FreeSpace { get; set; } = folder => new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace;
    internal TimeSpan StallTimeout { get; set; } = TimeSpan.FromSeconds(60);
    internal Func<int, TimeSpan> RetryDelay { get; set; } = failures => TimeSpan.FromSeconds(Math.Min(30, 2 << failures));

    /// <summary>The download that is running, or the last one. Null when there was none.</summary>
    public ModelDownloadStatus? Status
    {
        get
        {
            lock (_sync)
            {
                if (_status is null || _status.State != ModelDownloadStatus.Downloading)
                    return _status;

                var received = Interlocked.Read(ref _received);
                var seconds = _clock.Elapsed.TotalSeconds;
                return _status with
                {
                    ReceivedBytes = received,
                    BytesPerSecond = seconds > 2 ? (received - _receivedAtStart) / seconds : null
                };
            }
        }
    }

    /// <summary>Checks the request, then downloads in the background. Throws with a message for the console.</summary>
    public async Task<ModelDownloadStatus> StartAsync(string repo, string file, bool loadWhenReady, CancellationToken ct)
    {
        ThrowIfActive();
        if (!HubQuery.IsRepo(repo))
            throw new InvalidOperationException("This is not a model name from Hugging Face.");

        // Size and checksum come from Hugging Face, not from the browser.
        var model = (await hub.FilesAsync(repo, ct))?.FirstOrDefault(m => m.Name == file)
                    ?? throw new InvalidOperationException("This file was not found on Hugging Face. Search again.");

        var folder = FolderOf(repo);
        var parts = model.Parts.Select(p => (Part: p, Target: TargetOf(folder, p.Path))).ToList();
        if (File.Exists(parts[0].Target) && parts.All(p => File.Exists(p.Target)))
            throw new InvalidOperationException("This model is already on the server.");

        var kept = parts.Sum(p => LengthOf(p.Target) + LengthOf(PartialOf(p.Target, p.Part)));
        CheckSpace(model.SizeBytes - kept);

        lock (_sync)
        {
            ThrowIfActive();
            _cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
            _status = new ModelDownloadStatus(repo, file, ModelDownloadStatus.Downloading, kept, model.SizeBytes, null, null, null);
            _received = _receivedAtStart = 0;
            _clock = Stopwatch.StartNew();
            var token = _cancel.Token;
            _run = Task.Run(() => RunAsync(repo, parts, loadWhenReady, token), CancellationToken.None);
            return _status;
        }
    }

    /// <summary>Stops the download and removes what has arrived. Loading the finished model is stopped too.</summary>
    public async Task CancelAsync()
    {
        Task run;
        lock (_sync)
        {
            if (_status is not { Active: true })
                return;

            _cancel!.Cancel();
            run = _run;
        }

        await run;
    }

    /// <summary>Waits for the background work. For tests.</summary>
    internal Task WhenFinishedAsync() => _run;

    private async Task RunAsync(string repo, List<(HubPart Part, string Target)> parts, bool loadWhenReady, CancellationToken ct)
    {
        try
        {
            foreach (var (part, target) in parts)
            {
                if (File.Exists(target))
                {
                    Count(part.SizeBytes, fresh: false);
                    continue;
                }

                await DownloadAsync(repo, part, target, ct);
            }

            Set(s => s with { State = ModelDownloadStatus.Checking, ReceivedBytes = s.TotalBytes, BytesPerSecond = null });
            var model = await RegisterAsync(parts[0].Target);
            Set(s => s with { ModelId = model.Id });

            if (loadWhenReady)
            {
                Set(s => s with { State = ModelDownloadStatus.Loading });
                await LoadAsync(model.Id, ct);
            }

            Set(s => s with { State = ModelDownloadStatus.Done });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // A restart of the server keeps the partial file, so the download can go on later.
            if (!lifetime.ApplicationStopping.IsCancellationRequested)
                foreach (var (part, target) in parts)
                    TryDelete(PartialOf(target, part));

            Set(s => s with { State = ModelDownloadStatus.Cancelled, BytesPerSecond = null });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Download of {Repo} failed", repo);
            var message = ex is HubException or InvalidOperationException or TimeoutException or FileNotFoundException
                ? ex.Message
                : "The model could not be saved. Check that the models folder is writable and has free space.";
            Set(s => s with { State = ModelDownloadStatus.Failed, Error = message, BytesPerSecond = null });
        }
    }

    private async Task DownloadAsync(string repo, HubPart part, string target, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var partial = PartialOf(target, part);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var file = new FileStream(partial, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read))
        {
            if (file.Length > part.SizeBytes)
                file.SetLength(0);

            await HashExistingAsync(file, hash, ct);
            Count(file.Length, fresh: false);

            var failures = 0;
            while (file.Length < part.SizeBytes)
            {
                var before = file.Length;
                try
                {
                    await ReceiveAsync(repo, part, file, hash, ct);
                }
                catch (Exception ex) when (ex is HttpRequestException or HttpIOException or TimeoutException)
                {
                    // Only a run of failures without any progress ends the download.
                    failures = file.Length > before ? 1 : failures + 1;
                    if (failures >= MaxFailuresInARow)
                        throw new HubException("The connection to Hugging Face keeps breaking off. Start the download again to go on where it stopped.", ex);

                    logger.LogInformation("Download of {Repo} broke off at {Bytes} bytes and is tried again", repo, file.Length);
                    await Task.Delay(RetryDelay(failures), ct);
                }
            }
        }

        if (new FileInfo(partial).Length != part.SizeBytes
            || (part.Sha256 is { } expected && !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), expected, StringComparison.OrdinalIgnoreCase))
            || !GgufHeader.TryRead(partial, out _))
        {
            TryDelete(partial);
            throw new HubException("The file did not arrive correctly, so it was removed. Start the download again.");
        }

        File.Move(partial, target);
    }

    private async Task ReceiveAsync(string repo, HubPart part, FileStream file, IncrementalHash hash, CancellationToken ct)
    {
        using var stalled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stalled.CancelAfter(StallTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, HuggingFaceHub.FileUrl(repo, part.Path));
            if (file.Length > 0)
                request.Headers.Range = new RangeHeaderValue(file.Length, null);

            using var response = await clients.CreateClient(HuggingFaceHub.ClientName)
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stalled.Token);

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new HubException("The owner of this model wants people to ask for permission on Hugging Face first. Choose an upload of it that is open to everybody.");
            response.EnsureSuccessStatusCode();

            if (file.Length > 0 && response.StatusCode != HttpStatusCode.PartialContent)
            {
                // The server sent the whole file instead of the rest.
                Count(-file.Length, fresh: false);
                file.SetLength(0);
                hash.GetHashAndReset();
            }

            file.Position = file.Length;
            await using var body = await response.Content.ReadAsStreamAsync(stalled.Token);
            var buffer = new byte[256 * 1024];
            while (await body.ReadAsync(buffer, stalled.Token) is > 0 and var read)
            {
                if (file.Length + read > part.SizeBytes)
                    throw new HubException("The file on Hugging Face changed during the download. Start it again.");

                await file.WriteAsync(buffer.AsMemory(0, read), ct);
                hash.AppendData(buffer, 0, read);
                Count(read, fresh: true);
                stalled.CancelAfter(StallTimeout);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Hugging Face stopped sending.");
        }
    }

    private static async Task HashExistingAsync(FileStream file, IncrementalHash hash, CancellationToken ct)
    {
        file.Position = 0;
        var buffer = new byte[1024 * 1024];
        while (await file.ReadAsync(buffer, ct) is > 0 and var read)
            hash.AppendData(buffer, 0, read);
    }

    private async Task<ModelRecord> RegisterAsync(string path)
    {
        using var scope = scopes.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ModelRegistryService>().RegisterAsync(path);
    }

    private async Task LoadAsync(Guid id, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<RudraDbContext>();
        var model = await db.Models.FindAsync([id], ct) ?? throw new InvalidOperationException("The model was removed.");
        await manager.LoadAsync(model, ct);
        model.LastLoadedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(CancellationToken.None);
    }

    private void CheckSpace(long needed)
    {
        Directory.CreateDirectory(options.Value.ModelsDirectory);
        var free = FreeSpace(options.Value.ModelsDirectory);
        if (needed + DiskReserve > free)
            throw new InvalidOperationException(
                $"Not enough disk space: this model needs {Gigabytes(needed)} GB and {Gigabytes(Math.Max(0, free - DiskReserve))} GB can be used. Delete a model you do not need.");
    }

    private static string Gigabytes(long bytes) => (bytes / 1e9).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

    private string FolderOf(string repo) => Path.Combine([options.Value.ModelsDirectory, .. repo.Split('/')]);

    /// <summary>Only the file name is used: a path from outside never decides where a file is written.</summary>
    private static string TargetOf(string folder, string path)
    {
        var name = path.Split('/', '\\')[^1];
        return name.Length is > 5 and <= 200 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
            ? Path.Combine(folder, name)
            : throw new InvalidOperationException("This file has a name that cannot be saved.");
    }

    /// <summary>The checksum in the name keeps an old partial file from being continued with a newer upload.</summary>
    private static string PartialOf(string target, HubPart part) => $"{target}.{part.Sha256?[..12] ?? "new"}.part";

    private static long LengthOf(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left behind; the next download of this file replaces it.
        }
    }

    private void Count(long bytes, bool fresh)
    {
        Interlocked.Add(ref _received, bytes);
        if (!fresh)
            Interlocked.Add(ref _receivedAtStart, bytes);
    }

    private void Set(Func<ModelDownloadStatus, ModelDownloadStatus> change)
    {
        lock (_sync)
        {
            var received = _status!.State == ModelDownloadStatus.Downloading ? Interlocked.Read(ref _received) : _status.ReceivedBytes;
            _status = change(_status with { ReceivedBytes = received });
        }
    }

    private void ThrowIfActive()
    {
        lock (_sync)
        {
            if (_status is { Active: true })
                throw new InvalidOperationException("Another model is downloading now. Wait for it, or cancel it first.");
        }
    }
}
