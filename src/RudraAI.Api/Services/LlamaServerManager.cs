using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RudraAI.Api.Data;
using RudraAI.Api.Entities;
using RudraAI.Api.Options;

namespace RudraAI.Api.Services;

/// <param name="ContextSize">Tokens one answer can use: the instructions, the conversation and the answer itself.</param>
/// <param name="Threads">0 chooses the number that is fastest on this processor.</param>
public sealed record AppSettings(
    int ContextSize,
    int GpuLayers,
    int Threads,
    double Temperature,
    int MaxTokens,
    bool EnableThinking,
    string SystemPrompt,
    string ResponseLanguage)
{
    /// <summary>Always answer in English unless the user asks for another language.</summary>
    public const string EnglishFirst = "en";

    /// <summary>Answer in whatever language the user writes in.</summary>
    public const string MatchUser = "auto";

    public static AppSettings Default => new(
        ContextSize: 8192,
        GpuLayers: 99,
        Threads: 0,
        Temperature: 0.7,
        MaxTokens: 1024,
        EnableThinking: false,
        SystemPrompt: "You are Rudra AI, a helpful assistant. Answer directly and correctly. " +
            "Keep answers short unless the user asks for detail. If you are not sure, say so.",
        ResponseLanguage: EnglishFirst);
}

/// <summary>Settings persisted as rows in SystemSettings so the admin UI can change them at runtime.</summary>
public sealed class SettingsService(RudraDbContext db, IOptions<InferenceOptions> options)
{
    private static readonly ConcurrentDictionary<string, string> Keys = new()
    {
        ["contextSize"] = "contextSize",
        ["gpuLayers"] = "gpuLayers",
        ["threads"] = "threads",
        ["temperature"] = "temperature",
        ["maxTokens"] = "maxTokens",
        ["enableThinking"] = "enableThinking",
        ["systemPrompt"] = "systemPrompt",
        ["responseLanguage"] = "responseLanguage"
    };

    public async Task<AppSettings> GetAsync(CancellationToken ct)
    {
        var rows = await db.SystemSettings.AsNoTracking().ToDictionaryAsync(s => s.Key, s => s.Value, cancellationToken: ct);
        var d = AppSettings.Default;

        int Int(string key, int fallback) =>
            rows.TryGetValue(key, out var raw) && int.TryParse(raw, out var v) ? v : fallback;

        double Double(string key, double fallback) =>
            rows.TryGetValue(key, out var raw) && double.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : fallback;

        bool Bool(string key, bool fallback) =>
            rows.TryGetValue(key, out var raw) && bool.TryParse(raw, out var v) ? v : fallback;

        return new AppSettings(
            ContextSize: Int("contextSize", options.Value.DefaultContextSize),
            GpuLayers: Int("gpuLayers", d.GpuLayers),
            Threads: Int("threads", d.Threads),
            Temperature: Double("temperature", d.Temperature),
            MaxTokens: Int("maxTokens", d.MaxTokens),
            EnableThinking: Bool("enableThinking", d.EnableThinking),
            SystemPrompt: rows.TryGetValue("systemPrompt", out var sp) ? sp : d.SystemPrompt,
            ResponseLanguage: rows.TryGetValue("responseLanguage", out var lang) ? lang : d.ResponseLanguage);
    }

    public async Task<AppSettings> UpdateAsync(AppSettings settings, CancellationToken ct)
    {
        var rows = await db.SystemSettings.ToDictionaryAsync(s => s.Key, cancellationToken: ct);
        var now = DateTimeOffset.UtcNow;

        void Set(string key, string value)
        {
            if (rows.TryGetValue(key, out var existing))
            {
                existing.Value = value;
                existing.UpdatedAt = now;
            }
            else
            {
                db.SystemSettings.Add(new SystemSetting { Key = key, Value = value, UpdatedAt = now });
            }
        }

        Set("contextSize", settings.ContextSize.ToString());
        Set("gpuLayers", settings.GpuLayers.ToString());
        Set("threads", settings.Threads.ToString());
        Set("temperature", settings.Temperature.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Set("maxTokens", settings.MaxTokens.ToString());
        Set("enableThinking", settings.EnableThinking.ToString());
        Set("systemPrompt", settings.SystemPrompt);
        Set("responseLanguage", settings.ResponseLanguage);

        await db.SaveChangesAsync(ct);
        return settings;
    }
}

/// <param name="ContextSize">
/// Tokens one request can use in the running model. The saved setting can be newer than the loaded model.
/// </param>
public sealed record InferenceStatus(
    bool Running,
    string? ModelSlug,
    Guid? ModelId,
    int Port,
    int? Pid,
    DateTimeOffset? StartedAt,
    bool Ready = false,
    string? LastError = null,
    int? ContextSize = null)
{
    public static InferenceStatus Stopped(int port, string? lastError = null) =>
        new(false, null, null, port, null, null, false, lastError);
}

/// <summary>
/// Owns the llama-server child process: start, stop, switch models, and keep the last
/// lines of its log for the monitoring UI. Only one model is resident at a time.
/// </summary>
/// <remarks>
/// _gate is held for a whole load, unload or crash clean-up, so only one of them changes the
/// process at a time. _sync guards the fields below for the short reads done by other threads.
/// </remarks>
public sealed class LlamaServerManager(
    IOptions<InferenceOptions> options,
    IServiceScopeFactory scopes,
    IHttpClientFactory httpFactory,
    ILogger<LlamaServerManager> logger) : IAsyncDisposable
{
    private readonly InferenceOptions _options = options.Value;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _sync = new();
    private readonly LinkedList<string> _log = new();
    private Process? _process;
    private CancellationTokenSource? _loading;
    private bool _ready;
    private string? _lastError;
    private InferenceStatus _status = InferenceStatus.Stopped(options.Value.Port);

    /// <summary>Replaced in tests, which must not start a real llama-server.</summary>
    internal Func<ProcessStartInfo, Process?> StartProcess { get; set; } = Process.Start;

    public InferenceStatus Status
    {
        get
        {
            lock (_sync)
            {
                return _process is { HasExited: false }
                    ? _status with { Ready = _ready, LastError = _lastError }
                    : InferenceStatus.Stopped(_options.Port, _lastError);
            }
        }
    }

    public IReadOnlyList<string> RecentLog()
    {
        lock (_sync)
        {
            return _log.ToList();
        }
    }

    /// <summary>
    /// Stops the current model and loads this one. Returns once it answers requests; a load that
    /// fails or is cancelled stops the process it started and is reported in <see cref="Status"/>.
    /// </summary>
    /// <param name="onlyIfIdle">Leave a model that is already running alone and return its status.</param>
    public async Task<InferenceStatus> LoadAsync(ModelRecord model, CancellationToken ct, bool onlyIfIdle = false)
    {
        AppSettings settings;
        using (var scope = scopes.CreateScope())
            settings = await scope.ServiceProvider.GetRequiredService<SettingsService>().GetAsync(ct);

        return await LoadAsync(model, settings, onlyIfIdle, ct);
    }

    internal async Task<InferenceStatus> LoadAsync(ModelRecord model, AppSettings settings, bool onlyIfIdle, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        using var loading = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_sync) { _loading = loading; }
        try
        {
            if (onlyIfIdle && Status.Running)
                return Status;

            // Checked before the stop, so a bad choice does not take down the model in use.
            if (!File.Exists(model.FilePath))
                throw new FileNotFoundException($"The file for {model.DisplayName} is missing. Rescan the models folder.");

            await StopInternalAsync();
            try
            {
                await EnsurePortIsFreeAsync(loading.Token);
                var process = StartServer(model, settings);
                await WaitForServerAsync(process, model, loading.Token);
            }
            catch (Exception ex)
            {
                await StopInternalAsync();
                if (ex is OperationCanceledException && !ct.IsCancellationRequested)
                    throw new InvalidOperationException($"Loading {model.DisplayName} was cancelled.");
                throw;
            }

            lock (_sync)
            {
                _ready = true;
                _lastError = null;
            }

            return Status;
        }
        catch (Exception ex)
        {
            var message = ex is OperationCanceledException ? $"Loading {model.DisplayName} was cancelled." : ex.Message;
            AppendLog($"load failed: {message}");
            lock (_sync) { _lastError = message; }
            throw;
        }
        finally
        {
            lock (_sync) { _loading = null; }
            _gate.Release();
        }
    }

    /// <summary>
    /// Blocks inference requests until llama-server has finished loading the model.
    /// The process is reported as running before that point, and llama.cpp answers 503
    /// ("Loading model") until weights and context are ready.
    /// </summary>
    public async Task WaitUntilReadyAsync(CancellationToken ct)
    {
        // LoadAsync/UnloadAsync hold this gate for the whole transition, so waiting here
        // covers the gap between "load clicked" and "llama-server ready" as well.
        await _gate.WaitAsync(ct);
        try
        {
            if (!Status.Ready)
                throw new InvalidOperationException("No model is loaded. Open Models and load one first.");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Stops the model. A load that is still going on is cancelled, not waited for.</summary>
    public async Task<InferenceStatus> UnloadAsync()
    {
        CancellationTokenSource? loading;
        lock (_sync) { loading = _loading; }
        try
        {
            loading?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The load ended at this moment.
        }

        await _gate.WaitAsync();
        try
        {
            await StopInternalAsync();
            lock (_sync) { _lastError = null; }
            return Status;
        }
        finally
        {
            _gate.Release();
        }
    }

    internal static IReadOnlyList<string> BuildArguments(InferenceOptions options, AppSettings settings, ModelRecord model)
    {
        static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

        return
        [
            "--model", model.FilePath,
            "--host", options.Host,
            "--port", Number(options.Port),
            // llama-server divides this among the answers it writes at the same time.
            "--ctx-size", Number(settings.ContextSize * Math.Max(1, options.Parallel)),
            "--n-gpu-layers", Number(settings.GpuLayers),
            "--threads", Number(settings.Threads > 0 ? settings.Threads : ProcessorInfo.BestThreads()),
            "--parallel", Number(options.Parallel),
            "--cache-ram", Number(options.CacheRamMb),
            // Sliding-window models (Gemma 3) save a copy of their window on every turn, outside the
            // --cache-ram limit. The default of 32 copies can outgrow the model itself.
            "--ctx-checkpoints", "3",
            "--alias", model.Slug
        ];
    }

    /// <summary>True when a listener on this machine would clash with ours, or answer in its place.</summary>
    internal static bool IsPortTaken(IEnumerable<IPEndPoint> listeners, string host, int port)
    {
        static bool IsAny(IPAddress address) => address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any);

        var ours = IPAddress.TryParse(host, out var parsed) ? parsed : IPAddress.Loopback;
        return listeners.Any(l => l.Port == port && (l.Address.Equals(ours) || IsAny(l.Address) || IsAny(ours)));
    }

    /// <summary>Turns an exit code and the server's own log into one sentence for the console.</summary>
    internal static string DescribeExit(string modelName, int exitCode, IEnumerable<string> log)
    {
        // The buffer also holds earlier runs: look only at the lines since the last start.
        var lines = log.Reverse().TakeWhile(l => !l.StartsWith(StartMarker, StringComparison.Ordinal)).ToList();
        bool Logged(params string[] phrases) =>
            lines.Any(l => phrases.Any(p => l.Contains(p, StringComparison.OrdinalIgnoreCase)));

        // 137 is what Linux reports when it kills a process to free memory.
        if (exitCode == 137 || Logged("failed to allocate", "unable to allocate", "out of memory", "not enough memory", "bad_alloc", "ErrorOutOf"))
            return $"Not enough memory for {modelName}. Try a smaller model or a smaller context size.";

        if (Logged("unknown model architecture", "invalid magic", "is not within the file bounds"))
            return $"{modelName} is damaged or not supported by this version of llama.cpp.";

        return $"llama-server stopped while running {modelName} (exit code {exitCode}). See the log for details.";
    }

    private const string StartMarker = "starting: ";

    private async Task EnsurePortIsFreeAsync(CancellationToken ct)
    {
        // The server we just stopped can hold the port for a moment. One left over from an earlier
        // run keeps it, and would answer our health checks with the wrong model.
        for (var attempt = 0; IsPortTaken(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners(), _options.Host, _options.Port); attempt++)
        {
            if (attempt == 10)
                throw new InvalidOperationException(
                    $"Port {_options.Port} is already in use, probably by a llama-server left over from an earlier run. Close it and try again.");

            await Task.Delay(200, ct);
        }
    }

    private Process StartServer(ModelRecord model, AppSettings settings)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _options.ServerBinary,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (var argument in BuildArguments(_options, settings, model))
            psi.ArgumentList.Add(argument);

        AppendLog($"{StartMarker}{_options.ServerBinary} {string.Join(' ', psi.ArgumentList)}");

        Process process;
        try
        {
            process = StartProcess(psi) ?? throw new InvalidOperationException("The process did not start.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // The details name the full path, so they go to the log and not into the message.
            AppendLog(ex.Message);
            throw new InvalidOperationException("Could not start llama-server. Check the Inference:ServerBinary setting.", ex);
        }

        lock (_sync)
        {
            _process = process;
            _status = new InferenceStatus(true, model.Slug, model.Id, _options.Port, process.Id, DateTimeOffset.UtcNow,
                ContextSize: settings.ContextSize);
        }

        process.OutputDataReceived += (_, e) => { if (e.Data is not null) AppendLog(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) AppendLog(e.Data); };
        process.Exited += (_, _) => _ = OnExitedAsync(process, model.DisplayName);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.EnableRaisingEvents = true;
        return process;
    }

    private async Task WaitForServerAsync(Process process, ModelRecord model, CancellationToken ct)
    {
        var client = new LlamaClient(httpFactory.CreateClient("llama"));
        var waited = Stopwatch.StartNew();
        while (waited.Elapsed < TimeSpan.FromSeconds(_options.StartupTimeoutSeconds))
        {
            // Small models are ready within seconds; large ones do not need checking that often.
            await Task.Delay(waited.Elapsed < TimeSpan.FromSeconds(10) ? 200 : 1000, ct);

            var serving = !process.HasExited && await IsServingAsync(client, model.Slug, ct);
            if (process.HasExited)
            {
                await DrainOutputAsync(process);
                throw new InvalidOperationException(DescribeExit(model.DisplayName, process.ExitCode, RecentLog()));
            }

            if (serving)
                return;
        }

        throw new TimeoutException($"{model.DisplayName} was not ready within {_options.StartupTimeoutSeconds} seconds.");
    }

    /// <summary>True once the server is healthy and serves our model. Throws if it serves another one.</summary>
    private async Task<bool> IsServingAsync(LlamaClient client, string slug, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));

        IReadOnlyList<string> served;
        try
        {
            if (!await client.IsHealthyAsync(timeout.Token))
                return false;

            served = await client.GetModelIdsAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException
                                   || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return false;
        }

        return served.Contains(slug)
            ? true
            : throw new InvalidOperationException($"Another server is answering on port {_options.Port}. Close it and try again.");
    }

    /// <summary>Reports a server that died on its own. Runs after any load or unload in progress.</summary>
    private async Task OnExitedAsync(Process process, string modelName)
    {
        await _gate.WaitAsync();
        try
        {
            // An unload, a failed load or a switch already dealt with this process.
            if (!ReferenceEquals(_process, process))
                return;

            await DrainOutputAsync(process);
            var message = DescribeExit(modelName, process.ExitCode, RecentLog());
            logger.LogWarning("{Message}", message);
            lock (_sync) { _lastError = message; }
            await StopInternalAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Waits briefly for the last log lines, which usually say why the process exited.</summary>
    private static async Task DrainOutputAsync(Process process)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Stops the current process, if any. The caller holds the gate and decides about the last error.</summary>
    private async Task StopInternalAsync()
    {
        Process? process;
        lock (_sync)
        {
            process = _process;
            _process = null;
            _ready = false;
        }

        if (process is null)
            return;

        try
        {
            if (!process.HasExited)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(timeout.Token);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            logger.LogWarning(ex, "Failed to stop llama-server cleanly");
        }
        finally
        {
            process.Dispose();
            AppendLog("llama-server stopped");
        }
    }

    private void AppendLog(string line)
    {
        logger.LogDebug("{Line}", line);
        lock (_sync)
        {
            _log.AddLast(line);
            while (_log.Count > 400)
                _log.RemoveFirst();
        }
    }

    // The gate is not disposed: the exit handler of the process stopped here may still wait on it.
    public async ValueTask DisposeAsync() => await UnloadAsync();
}
