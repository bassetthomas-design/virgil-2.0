using Virgil.Contracts.Actions;
using Virgil.Core.Actions;
using Virgil.Core.Processes;
using Virgil.Core.Resources;
using Xunit;

namespace Virgil.Tests;

public sealed class LotRS1FullShutdownTests
{
    [Fact]
    public async Task RequestsAnImmediateFullShutdownOnlyOnceWithTheConfirmedPlan()
    {
        var clock = new TestClock();
        var confirmation = new ConfirmationService(clock);
        var runner = new FakeRunner();
        var requester = new FullShutdownRequester(runner, confirmation);
        var plan = Issue(confirmation, FullShutdownRequester.CreatePreview());

        runner.BeforeLaunch = () => Assert.Equal(PlanRejectionReason.AlreadyUsed,
            confirmation.Validate(plan, FullShutdownRequester.CreatePreview()).Reason);
        Assert.True(await requester.RequestAsync(plan, default));
        Assert.False(await requester.RequestAsync(plan, default));

        var request = Assert.Single(runner.Requests);
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), request.FileName);
        Assert.Equal(new[] { "/s", "/t", "0" }, request.Arguments);
        Assert.Equal(ProcessWindowMode.Hidden, request.WindowMode);
        Assert.True(request.WaitForExit);
        Assert.False(request.UseShellExecute);
        Assert.Null(request.RawArguments);
        Assert.Null(request.Verb);
    }

    [Fact]
    public async Task RejectsMissingMismatchedAndExpiredPlansWithoutLaunching()
    {
        var clock = new TestClock();
        var confirmation = new ConfirmationService(clock);
        var runner = new FakeRunner();
        var requester = new FullShutdownRequester(runner, confirmation);
        var preview = FullShutdownRequester.CreatePreview();
        var wrongAction = Issue(confirmation, preview with { ActionId = "test.other-action" });
        var wrongArguments = Issue(confirmation, preview with { Parameters = new Dictionary<string, string>() });
        var expired = Issue(confirmation, preview);
        Assert.False(await requester.RequestAsync(null, default));
        Assert.False(await requester.RequestAsync(wrongAction, default));
        Assert.False(await requester.RequestAsync(wrongArguments, default));

        clock.Now += ConfirmationService.MaximumLifetime;
        Assert.False(await requester.RequestAsync(expired, default));
        Assert.Empty(runner.Requests);
    }

    [Theory]
    [InlineData(true, 5, null, false)]
    [InlineData(false, null, "launch error", false)]
    [InlineData(false, null, null, true)]
    public async Task ReportsFailureForNonzeroExitLaunchErrorOrException(
        bool started, int? exitCode, string? launchError, bool throwOnLaunch)
    {
        var confirmation = new ConfirmationService(new TestClock());
        var runner = new FakeRunner
        {
            LaunchResult = new(started, exitCode, launchError),
            BeforeLaunch = throwOnLaunch ? () => throw new InvalidOperationException() : null
        };
        var requester = new FullShutdownRequester(runner, confirmation);

        Assert.False(await requester.RequestAsync(Issue(confirmation, FullShutdownRequester.CreatePreview()), default));
        Assert.Single(runner.Requests);
    }

    private static ConfirmedPlan Issue(ConfirmationService confirmation, ActionPreview preview) =>
        confirmation.Issue(preview, new ConfirmationConsent(ConfirmationLevel.Simple, null));

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeRunner : IProcessRunner
    {
        public List<ProcessLaunchRequest> Requests { get; } = [];
        public ProcessLaunchResult LaunchResult { get; init; } = new(true, 0);
        public Action? BeforeLaunch { get; set; }

        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            BeforeLaunch?.Invoke();
            return Task.FromResult(LaunchResult);
        }
    }
}
