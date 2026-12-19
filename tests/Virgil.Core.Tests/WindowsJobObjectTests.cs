using Virgil.Infrastructure.LocalAi;
using Xunit;

namespace Virgil.Tests;

public sealed class WindowsJobObjectTests
{
    [Fact]
    [Trait("Category", "Windows")]
    public void AnUnnamedJobCanBeCreatedAndDisposedWithoutElevation()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var job = new WindowsJobObject();
        job.Dispose();
    }

    [Fact]
    [Trait("Category", "Windows")]
    public void TwoUnnamedJobsCanBeOwnedConcurrently()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var first = new WindowsJobObject();
        using var second = new WindowsJobObject();
    }
}

public sealed class LocalAiPortsTests
{
    [Fact]
    public void PicksAndReleasesAnEphemeralLoopbackPort()
    {
        var port = LocalAiPorts.PickEphemeral();
        Assert.InRange(port, 1, 65535);
    }
}
