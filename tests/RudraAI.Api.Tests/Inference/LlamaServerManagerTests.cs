using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using RudraAI.Api.Entities;
using RudraAI.Api.Options;
using RudraAI.Api.Services;

namespace RudraAI.Api.Tests.Inference;

/// <summary>A harmless system command stands in for llama-server, and a stub answers its HTTP calls.</summary>
public sealed class LlamaServerManagerTests : IAsyncLifetime
{
    private readonly string _file = Path.GetTempFileName();
    private readonly StubHttp _http = new();
    private readonly List<Process> _started = [];
    private readonly LlamaServerManager _manager;
    private readonly int _port = FreePort();

    public LlamaServerManagerTests()
    {
        _manager = NewManager();
        _http.Reply = path => Serving(path, "small");
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _manager.DisposeAsync();
        File.Delete(_file);
    }

    [Fact]
    public async Task Load_waits_while_the_port_refuses_connections()
    {
        var calls = 0;
        _http.Reply = path => ++calls <= 2 ? throw new HttpRequestException("connection refused") : Serving(path, "small");

        var status = await LoadAsync("small");

        Assert.True(status is { Running: true, Ready: true, ModelSlug: "small", LastError: null, ContextSize: 8192 });
    }

    [Fact]
    public async Task Cancelled_load_stops_its_process_and_says_so()
    {
        _http.Reply = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(1));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LoadAsync("small", ct: cancel.Token));

        Assert.True(_manager.Status is { Running: false, Ready: false, ModelSlug: null });
        Assert.Contains("cancelled", _manager.Status.LastError);
        AssertStopped(_started.Single());
    }

    [Fact]
    public async Task Unload_ends_a_load_that_is_still_going_on()
    {
        _http.Reply = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        var load = LoadAsync("small");
        await WaitUntilAsync(() => _manager.Status.Running);

        var status = await _manager.UnloadAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(status is { Running: false, LastError: null });
        Assert.Contains("cancelled", (await Assert.ThrowsAsync<InvalidOperationException>(() => load)).Message);
        AssertStopped(_started.Single());
    }

    [Fact]
    public async Task Load_fails_without_starting_anything_when_the_port_is_taken()
    {
        var leftover = new TcpListener(IPAddress.Loopback, _port);
        leftover.Start();
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => LoadAsync("small"));
        }
        finally
        {
            leftover.Stop();
        }

        Assert.Empty(_started);
        Assert.Contains($"Port {_port} is already in use", _manager.Status.LastError);
    }

    [Fact]
    public async Task Load_fails_when_another_model_answers()
    {
        _http.Reply = path => Serving(path, "someone-else");

        await Assert.ThrowsAsync<InvalidOperationException>(() => LoadAsync("small"));

        Assert.False(_manager.Status.Running);
        Assert.Contains("Another server", _manager.Status.LastError);
        AssertStopped(_started.Single());
    }

    [Fact]
    public async Task Load_reports_why_the_server_exited_and_the_next_load_clears_it()
    {
        _manager.StartProcess = _ => Run("echo ggml: failed to allocate buffer", exitCode: 3);
        _http.Reply = _ => throw new HttpRequestException("connection refused");

        await Assert.ThrowsAsync<InvalidOperationException>(() => LoadAsync("small"));
        Assert.Contains("Not enough memory", _manager.Status.LastError);

        _manager.StartProcess = _ => Track(LongRunning());
        _http.Reply = path => Serving(path, "small");
        Assert.Null((await LoadAsync("small")).LastError);
    }

    [Fact]
    public async Task Missing_binary_gives_a_message_without_the_full_path()
    {
        await using var manager = NewManager(Path.Combine(Path.GetTempPath(), "no-such-folder", "llama-server"));
        manager.StartProcess = Process.Start;

        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.LoadAsync(Model("small"), AppSettings.Default, false, default));

        Assert.Contains("Inference:ServerBinary", manager.Status.LastError);
        Assert.DoesNotContain("no-such-folder", manager.Status.LastError);
    }

    [Fact]
    public async Task Crash_after_loading_is_reported_until_the_model_is_unloaded()
    {
        await LoadAsync("small");

        _started.Single().Kill();
        await WaitUntilAsync(() => _manager.Status.LastError is not null);

        Assert.True(_manager.Status is { Running: false, Ready: false });
        await Assert.ThrowsAsync<InvalidOperationException>(() => _manager.WaitUntilReadyAsync(default));
        Assert.Null((await _manager.UnloadAsync()).LastError);
    }

    [Fact]
    public async Task Switching_models_is_not_disturbed_by_the_exit_of_the_old_process()
    {
        await LoadAsync("small");
        _http.Reply = path => Serving(path, "large");
        await LoadAsync("large");

        AssertStopped(_started[0]);
        await Task.Delay(500); // time for a late exit event of the first process

        Assert.True(_manager.Status is { Running: true, Ready: true, ModelSlug: "large", LastError: null });
    }

    [Fact]
    public async Task Model_with_a_missing_file_leaves_the_current_one_running()
    {
        await LoadAsync("small");
        var gone = Model("gone");
        gone.FilePath += ".missing";

        await Assert.ThrowsAsync<FileNotFoundException>(() => _manager.LoadAsync(gone, AppSettings.Default, false, default));

        Assert.True(_manager.Status is { Ready: true, ModelSlug: "small" });
        Assert.DoesNotContain(Path.GetTempPath(), _manager.Status.LastError);
    }

    [Fact]
    public async Task Automatic_load_does_not_replace_a_running_model()
    {
        await LoadAsync("small");

        var status = await _manager.LoadAsync(Model("large"), AppSettings.Default, onlyIfIdle: true, default);

        Assert.Equal("small", status.ModelSlug);
        Assert.Single(_started);
    }

    [Fact]
    public void Arguments_limit_slots_and_prompt_memory()
    {
        var arguments = LlamaServerManager.BuildArguments(new InferenceOptions(), AppSettings.Default, Model("small"));

        string After(string flag) => arguments[arguments.ToList().IndexOf(flag) + 1];
        Assert.Equal("1", After("--parallel"));
        Assert.Equal("512", After("--cache-ram"));
        Assert.Equal("3", After("--ctx-checkpoints"));
        Assert.Equal("8192", After("--ctx-size"));
        Assert.Equal("small", After("--alias"));
    }

    [Theory]
    [InlineData("127.0.0.1", 8081, true)]
    [InlineData("0.0.0.0", 8081, true)]
    [InlineData("::", 8081, true)]
    [InlineData("192.168.1.5", 8081, false)]
    [InlineData("127.0.0.1", 8082, false)]
    public void Port_check_looks_at_address_and_port(string listener, int port, bool taken) =>
        Assert.Equal(taken, LlamaServerManager.IsPortTaken([new IPEndPoint(IPAddress.Parse(listener), port)], "127.0.0.1", 8081));

    [Theory]
    [InlineData(1, "ggml_vulkan: ErrorOutOfDeviceMemory", "Not enough memory")]
    [InlineData(137, "", "Not enough memory")]
    [InlineData(1, "error loading model: unknown model architecture: 'x'", "not supported")]
    [InlineData(1, "something else", "exit code 1")]
    public void Exit_is_explained_from_the_log(int exitCode, string line, string expected) =>
        Assert.Contains(expected, LlamaServerManager.DescribeExit("Small", exitCode, ["starting: b", line]));

    [Fact]
    public void Exit_is_not_explained_by_the_log_of_an_earlier_run() =>
        Assert.DoesNotContain("memory", LlamaServerManager.DescribeExit("Small", 1, ["starting: a", "out of memory", "starting: b", "bye"]));

    private Task<InferenceStatus> LoadAsync(string slug, CancellationToken ct = default) =>
        _manager.LoadAsync(Model(slug), AppSettings.Default, onlyIfIdle: false, ct);

    private ModelRecord Model(string slug) => new() { Slug = slug, DisplayName = slug, FilePath = _file };

    private LlamaServerManager NewManager(string binary = "llama-server") => new(
        Microsoft.Extensions.Options.Options.Create(new InferenceOptions { ServerBinary = binary, Port = _port }),
        scopes: null!,
        _http,
        NullLogger<LlamaServerManager>.Instance)
    {
        StartProcess = _ => Track(LongRunning())
    };

    private Process Track(Process process)
    {
        // A second handle, because the manager disposes its own.
        _started.Add(Process.GetProcessById(process.Id));
        return process;
    }

    private static Process LongRunning() =>
        OperatingSystem.IsWindows() ? Start("ping", "-n", "60", "127.0.0.1") : Start("sleep", "60");

    private static Process Run(string command, int exitCode) =>
        OperatingSystem.IsWindows()
            ? Start("cmd", "/c", $"{command}& exit {exitCode}")
            : Start("sh", "-c", $"{command}; exit {exitCode}");

    private static Process Start(string file, params string[] arguments) =>
        Process.Start(new ProcessStartInfo(file, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        })!;

    private static void AssertStopped(Process process) => Assert.True(process.WaitForExit(5000), "The process is still running.");

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
            await Task.Delay(50);

        Assert.True(condition());
    }

    private static HttpResponseMessage Serving(string path, string alias) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            path == "/health" ? """{"status":"ok"}""" : $$"""{"data":[{"id":"{{alias}}"}]}""", Encoding.UTF8, "application/json")
    };

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private sealed class StubHttp : HttpMessageHandler, IHttpClientFactory
    {
        public Func<string, HttpResponseMessage> Reply { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false) { BaseAddress = new Uri("http://127.0.0.1") };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(Reply(request.RequestUri!.AbsolutePath));
    }
}
