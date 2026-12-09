using System.Reflection;
using Virgil.Contracts;
using Virgil.ElevatedHelper;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC22NettoyageSystemeTests
{
    [Fact]
    public void T1_ComponentCleanup()
    {
        var command = Command(InterventionId.CleanComponentStore);
        Assert.Equal("dism.exe", command.FileName);
        Assert.Equal(new[] { "/Online", "/Cleanup-Image", "/StartComponentCleanup" }, command.Arguments);
        Assert.True(command.NonInterruptible);
    }

    [Fact]
    public void T2_ResetBaseRemainsForbidden()
    {
        var method = typeof(ElevatedActionAllowlist).GetMethod("IsForbiddenArgument", BindingFlags.NonPublic | BindingFlags.Static)!;
        foreach (var value in new[] { "/ResetBase", "/resetbase" })
            Assert.True((bool)method.Invoke(null, [value])!);
        foreach (var value in new[] { "/StartComponentCleanup", "Delete-DeliveryOptimizationCache", "-Force" })
            Assert.False((bool)method.Invoke(null, [value])!);
        var allowlist = new ElevatedActionAllowlist();
        foreach (var id in Enum.GetValues<InterventionId>())
            if (allowlist.TryGet(id, "C:", out var spec))
                foreach (var command in spec.Commands)
                    Assert.DoesNotContain("/ResetBase", command.Arguments, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void T3_CacheCommands()
    {
        var delivery = Command(InterventionId.CleanDeliveryOptimizationCache);
        Assert.Equal("powershell.exe", delivery.FileName);
        Assert.Equal(new[] { "-NoProfile", "-NonInteractive", "-Command", "Delete-DeliveryOptimizationCache", "-Force" }, delivery.Arguments);
        Assert.True(delivery.NonInterruptible);
        var update = Command(InterventionId.CleanWindowsUpdateCache);
        Assert.Equal("virgil-wu-download-cleanup", update.FileName);
        Assert.Empty(update.Arguments);
        Assert.False(update.NonInterruptible);
    }

    private static ElevatedCommandSpec Command(InterventionId id)
    {
        Assert.True(new ElevatedActionAllowlist().TryGet(id, "C:", out var spec));
        Assert.False(spec.RebootRequiredOnSuccess);
        return Assert.Single(spec.Commands);
    }
}
