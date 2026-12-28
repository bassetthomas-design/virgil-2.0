using System.ComponentModel;
using Virgil.Infrastructure.Processes;
using Xunit;

namespace Virgil.Tests;

public sealed class LotRS1InstallerTrackingTests
{
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task TracksTheSetupChildWhenTheLauncherExitsOrCannotBeRead(bool launcherUnreadable, bool knowsProcessId)
    {
        const string stem = "Virgil-2.0.0-win-x64-setup";
        var sample = 0;
        await InstallerProcessLifetime.WaitForCompletionAsync(stem + ".exe", knowsProcessId ? 10u : null, () =>
        {
            if (launcherUnreadable)
                throw new Win32Exception(5);
            return sample > 0;
        }, () =>
        {
            return sample switch
            {
                0 => [new(10, 4, stem + ".exe")],
                1 => [new(11, 10, stem + ".tmp")],
                2 => throw new Win32Exception(5),
                3 => [new(14, 40, stem + ".exe"), new(15, 14, stem + ".tmp")],
                _ => [new(12, 11, "Virgil.App.exe"), new(13, 30, stem + ".tmp")]
            };
        }, id => id != 13, () =>
        {
            sample++;
            Assert.InRange(sample, 1, 4);
            return Task.CompletedTask;
        });

        Assert.Equal(4, sample);
    }
}
