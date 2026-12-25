using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RudraAI.Api.Data;
using RudraAI.Api.Entities;
using RudraAI.Api.Options;

namespace RudraAI.Api.Services;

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
        Threads: 4,
        Temperature: 0.7,
        MaxTokens: 1024,
        EnableThinking: false,
        SystemPrompt: "You are Rudra AI, a helpful assistant.",
        ResponseLanguage: EnglishFirst);
}

/// <summary>Settings persisted as rows in SystemSettings so the admin UI can change them at runtime.</summary>
public sealed class SettingsService(RudraDbContext db)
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
            ContextSize: Int("contextSize", d.ContextSize),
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

public sealed record InferenceStatus(
    bool Running,
    string? ModelSlug,
    Guid? ModelId,
    int Port,
    int? Pid,
    DateTimeOffset? StartedAt,
    bool Ready = false,
    string? LastError = null)
{
    public static InferenceStatus Stopped(int port, string? lastError = null) =>
        new(false, null, null, port, null, null, false, lastError);
}

/// <summary>
/// Owns the llama-server child process: start, stop, switch models, and keep the last
/// lines of its log for the monitoring UI. Only one model is resident at a time.
/// </summary>
public sealed class LlamaServerManager(
    IOptions<InferenceOptions> options,
    IServiceScopeFactory scopes,
    IHttpClientFactory httpFactory,
    ILogger<LlamaServerManager> logger) : IAsyncDisposable
{
    private readonly InferenceOptions _options = options.Value;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly LinkedList<string> _log = new();
    private Process? _process;
    private volatile bool _ready;
    private InferenceStatus _status = InferenceStatus.Stopped(options.Value.Port);

    public InferenceStatus Status
    {
        get
        {
            lock (_log)
            {
                return _status with { Running = _process is { HasExited: false }, Ready = _ready };
            }
        }
    }

    public IReadOnlyList<string> RecentLog()
    {
        lock (_log)
        {
            return _log.ToList();
        }
    }

    public async Task<InferenceStatus> LoadAsync(ModelRecord model, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await StopInternalAsync();

            using var scope = scopes.CreateScope();
            var settings = await scope.ServiceProvider.GetRequiredService<SettingsService>().GetAsync(ct);

            if (!File.Exists(model.FilePath))
                throw new FileNotFoundException($"Model file not found: {model.FilePath}");

            var psi = new ProcessStartInfo
            {
                FileName = _options.ServerBinary,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            psi.ArgumentList.Add("--model");
            psi.ArgumentList.Add(model.FilePath);
            psi.ArgumentList.Add("--host");
            psi.ArgumentList.Add(_options.Host);
            psi.ArgumentList.Add("--port");
            psi.ArgumentList.Add(_options.Port.ToString());
            psi.ArgumentList.Add("--ctx-size");
            psi.ArgumentList.Add(settings.ContextSize.ToString());
            psi.ArgumentList.Add("--n-gpu-layers");
            psi.ArgumentList.Add(settings.GpuLayers.ToString());
            psi.ArgumentList.Add("--threads");
            psi.ArgumentList.Add(settings.Threads.ToString());
            psi.ArgumentList.Add("--alias");
            psi.ArgumentList.Add(model.Slug);

            AppendLog($"starting: {_options.ServerBinary} {string.Join(' ', psi.ArgumentList)}");

            try
            {
                _process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start llama-server.");
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                throw new InvalidOperationException(
                    $"Could not start '{_options.ServerBinary}'. Check Inference:ServerBinary. Details: {ex.Message}", ex);
            }

            _process.OutputDataReceived += (_, e) => { if (e.Data is not null) AppendLog(e.Data); };
            _process.ErrorDataReceived += (_, e) => { if (e.Data is not null) AppendLog(e.Data); };
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
            _process.EnableRaisingEvents = true;
            _process.Exited += (_, _) =>
            {
                _ready = false;
                AppendLog("llama-server exited");
                lock (_log) { _status = InferenceStatus.Stopped(_options.Port); }
            };

            _status = new InferenceStatus(true, model.Slug, model.Id, _options.Port, _process.Id, DateTimeOffset.UtcNow);

            var client = httpFactory.CreateClient("llama");
            var deadline = DateTimeOffset.UtcNow.AddSeconds(_options.StartupTimeoutSeconds);
            while (DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(700, ct);
                if (_process.HasExited)
                    throw new InvalidOperationException($"llama-server exited with code {_process.ExitCode}. See the log for details.");
                if (await client.GetAsync("/health", ct) is { IsSuccessStatusCode: true })
                {
                    _ready = true;
                    return Status;
                }
            }

            await StopInternalAsync();
            throw new TimeoutException($"llama-server did not become ready within {_options.StartupTimeoutSeconds}s.");
        }
        finally
        {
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
            if (_ready && _process is { HasExited: false })
                return;

            throw new InvalidOperationException(_process is null
                ? "No model is loaded. Open Models and load one first."
                : "The model is still loading. Try again in a moment.");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<InferenceStatus> UnloadAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await StopInternalAsync();
            return Status;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task StopInternalAsync()
    {
        _ready = false;
        if (_process is null)
            return;

        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(15)).Token);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            logger.LogWarning(ex, "Failed to stop llama-server cleanly");
        }
        finally
        {
            _ready = false;
            _process.Dispose();
            _process = null;
            AppendLog("llama-server stopped");
            lock (_log) { _status = InferenceStatus.Stopped(_options.Port); }
        }
    }

    private void AppendLog(string line)
    {
        logger.LogDebug("{Line}", line);
        lock (_log)
        {
            _log.AddLast(line);
            while (_log.Count > 400)
                _log.RemoveFirst();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await UnloadAsync();
        _gate.Dispose();
    }
}
