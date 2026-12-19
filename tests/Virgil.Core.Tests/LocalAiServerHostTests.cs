using System.Net;
using System.Net.Http;
using Virgil.Core.LocalAi;
using Virgil.Infrastructure.LocalAi;
using Xunit;

namespace Virgil.Tests;

public sealed class LocalAiServerHostTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("Virgil-M3-").FullName;
    private readonly Launcher _launcher = new();
    private int _port = 49152;
    private int _requests;
    private string Executable => Path.Combine(_directory, LocalAiServerArguments.ServerFileName);
    private string Model => Path.Combine(_directory, "model.fixture");

    public LocalAiServerHostTests()
    {
        File.WriteAllText(Executable, string.Empty);
        File.WriteAllText(Model, string.Empty);
    }

    [Theory]
    [InlineData(true, LocalAiServerFailure.RuntimeMissing)]
    [InlineData(false, LocalAiServerFailure.ModelMissing)]
    public async Task MissingFilesPreventLaunch(bool runtimeMissing, LocalAiServerFailure expected)
    {
        File.Delete(runtimeMissing ? Executable : Model);
        await using var host = CreateHost();

        Assert.Equal(expected, await host.StartAsync(default));
        Assert.Empty(_launcher.Launches);
        Assert.False(host.IsRunning);
    }

    [Fact]
    public async Task RunningHostStartsOnceWithTheExpectedArguments()
    {
        await using var host = CreateHost();

        Assert.Equal(LocalAiServerFailure.None, await host.StartAsync(default));
        Assert.Equal(LocalAiServerFailure.None, await host.StartAsync(default));

        Assert.True(host.IsRunning);
        var launch = Assert.Single(_launcher.Launches);
        Assert.Equal(Executable, launch.Executable);
        Assert.Equal("127.0.0.1", Value(launch.Arguments, "--host"));
        Assert.Equal("49152", Value(launch.Arguments, "--port"));
        Assert.Equal(Model, Value(launch.Arguments, "-m"));
        Assert.Contains("--no-repack", launch.Arguments);
        Assert.Equal("1", Value(launch.Arguments, "-np"));
        Assert.Equal("8192", Value(launch.Arguments, "-c"));
        Assert.Matches("^[0-9a-f]{64}$", Value(launch.Arguments, "--api-key"));
        Assert.Equal(1, _requests);
    }

    [Fact]
    public async Task IdempotentStopAllowsRestartWithADifferentKeyAndPort()
    {
        await using var host = CreateHost();
        Assert.Equal(LocalAiServerFailure.None, await host.StartAsync(default));
        var first = Assert.Single(_launcher.Launches);
        await host.StopAsync(default);
        await host.StopAsync(default);

        Assert.False(host.IsRunning);
        AssertStopped(first.Process);
        Assert.Equal(LocalAiServerFailure.None, await host.StartAsync(default));
        Assert.True(host.IsRunning);
        Assert.Equal(2, _launcher.Launches.Count);
        var second = _launcher.Launches[1];
        Assert.NotEqual(Value(first.Arguments, "--port"), Value(second.Arguments, "--port"));
        Assert.NotEqual(Value(first.Arguments, "--api-key"), Value(second.Arguments, "--api-key"));
    }

    [Fact]
    public async Task ExitingDuringStartupFailsAndReleasesTheProcess()
    {
        _launcher.ExitedOnLaunch = true;
        await using var host = CreateHost();

        Assert.Equal(LocalAiServerFailure.StartFailed, await host.StartAsync(default));
        Assert.False(host.IsRunning);
        Assert.Equal(0, _requests);
        AssertStopped(Assert.Single(_launcher.Launches).Process);
    }

    [Fact]
    public async Task LaunchExceptionBecomesStartFailed()
    {
        _launcher.ThrowOnStart = true;
        await using var host = CreateHost();

        Assert.Equal(LocalAiServerFailure.StartFailed, await host.StartAsync(default));
        Assert.False(host.IsRunning);
        Assert.Equal(0, _requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AskWhileStoppedDoesNotSendARequest(bool processExited)
    {
        await using var host = CreateHost();
        if (processExited)
        {
            Assert.Equal(LocalAiServerFailure.None, await host.StartAsync(default));
            Assert.Single(_launcher.Launches).Process.HasExited = true;
        }
        var callsBeforeAsk = _requests;

        var answer = await host.AskAsync([new("user", "hello")], default);

        Assert.False(host.IsRunning);
        Assert.Equal(LocalAiServerFailure.NotRunning, answer.Failure);
        Assert.Equal(callsBeforeAsk, _requests);
    }

    [Fact]
    public async Task AskUsesTheKeyFromTheCurrentLaunchAndDisposeStopsTheServer()
    {
        using var handler = new Handler(request => request.Method == HttpMethod.Get
            ? Response(HttpStatusCode.OK, """{"status":"ok"}""")
            : Response(HttpStatusCode.OK, """{"choices":[{"message":{"content":"answer"}}]}"""));
        await using (var host = CreateHost(handler: handler))
        {
            Assert.Equal(LocalAiServerFailure.None, await host.StartAsync(default));
            var answer = await host.AskAsync([new("user", "question")], default);
            Assert.Equal("answer", answer.Text);
            Assert.Equal(Value(Assert.Single(_launcher.Launches).Arguments, "--api-key"), handler.LastAuthorization);
        }

        AssertStopped(Assert.Single(_launcher.Launches).Process);
        Assert.True(handler.Disposed);
    }

    [Theory]
    [InlineData(false, LocalAiServerFailure.NotReady)]
    [InlineData(true, LocalAiServerFailure.Cancelled)]
    public async Task UnhealthyOrCancelledStartupReleasesTheProcessAndClient(bool cancel, LocalAiServerFailure expected)
    {
        using var source = new CancellationTokenSource();
        using var handler = new Handler(_ =>
        {
            if (cancel) source.Cancel();
            return Response(HttpStatusCode.ServiceUnavailable, "");
        });
        await using var host = CreateHost(cancel ? TimeSpan.FromSeconds(5) : TimeSpan.FromMilliseconds(100), handler);

        Assert.Equal(expected, await host.StartAsync(source.Token));
        Assert.False(host.IsRunning);
        AssertStopped(Assert.Single(_launcher.Launches).Process);
        Assert.True(handler.Disposed);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private LocalAiServerHost CreateHost(TimeSpan? timeout = null, Handler? handler = null) =>
        new(_directory, Model, _launcher, () => _port++, (port, key) => new LocalAiHttpClient(handler ?? new Handler(_ =>
        {
            _requests++;
            return Response(HttpStatusCode.OK, """{"status":"ok"}""");
        }), port, key), timeout ?? TimeSpan.FromSeconds(5));

    private static void AssertStopped(FakeProcess process) => Assert.Equal(new[] { "kill", "wait", "dispose" }, process.StopSteps);
    private static string Value(string[] arguments, string option) => arguments[Array.IndexOf(arguments, option) + 1];
    private static HttpResponseMessage Response(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body) };

    private sealed class Launcher : ILocalAiProcessLauncher
    {
        public bool ExitedOnLaunch { get; set; }
        public bool ThrowOnStart { get; set; }
        public List<(string Executable, string[] Arguments, FakeProcess Process)> Launches { get; } = [];

        public ILocalAiProcess Start(string executablePath, IReadOnlyList<string> arguments)
        {
            if (ThrowOnStart) throw new InvalidOperationException(string.Join(' ', arguments));
            var process = new FakeProcess { HasExited = ExitedOnLaunch };
            Launches.Add((executablePath, arguments.ToArray(), process));
            return process;
        }
    }

    private sealed class FakeProcess : ILocalAiProcess
    {
        public bool HasExited { get; set; }
        public List<string> StopSteps { get; } = [];
        public Task WaitForExitAsync(CancellationToken ct) { StopSteps.Add("wait"); return Task.CompletedTask; }
        public ValueTask DisposeAsync() { StopSteps.Add("dispose"); return ValueTask.CompletedTask; }
        public void Kill() { StopSteps.Add("kill"); HasExited = true; }
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public string? LastAuthorization { get; private set; }
        public bool Disposed { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastAuthorization = request.Headers.Authorization?.Parameter;
            return Task.FromResult(respond(request));
        }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }
}
