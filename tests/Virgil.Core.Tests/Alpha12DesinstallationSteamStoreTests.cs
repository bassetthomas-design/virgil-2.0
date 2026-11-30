using Virgil.Contracts.Actions;
using Virgil.Contracts.Applications;
using Virgil.Core.Actions;
using Virgil.Core.Applications;
using Xunit;

namespace Virgil.Tests;

public sealed class Alpha12DesinstallationSteamStoreTests
{
    private const string SteamUri = "steam://uninstall/730";
    private static readonly ApplicationUninstallConfirmation Consent = new()
    { ExplicitlyConfirmed = true, ReinforcedConfirmed = true };

    [Theory]
    [InlineData(""" "C:\Program Files (x86)\Steam\steam.exe" steam://uninstall/730""")]
    [InlineData("C:/Program Files (x86)/Steam/steam.exe/ steam://uninstall/730")]
    public async Task RegistrySteamCommandLaunchesOnlyOfficialUri(string command)
    {
        var application = Convert(command);
        Assert.Equal(ApplicationUninstallKind.Steam, application.UninstallKind);
        Assert.Equal(SteamUri, application.UninstallCommand);
        foreach (var invalid in new[]
        {
            """ "C:\Tools\notsteam.exe" steam://uninstall/730""",
            command.Replace("/730", "/0", StringComparison.Ordinal),
            command.Replace("/730", "/-1", StringComparison.Ordinal),
            command.Replace("/730", "/abc", StringComparison.Ordinal),
            command + " && calc", command + " | calc", command + " ; calc", command + " extra"
        })
            Assert.NotEqual(ApplicationUninstallKind.Steam, Convert(invalid).UninstallKind);
        var launcher = new Launcher(null);
        var authority = new ConfirmationService(TimeProvider.System);
        var validator = new ApplicationUninstallCommandValidator();
        var validation = validator.Validate(application);
        Assert.Equal(ApplicationCommandValidationStatus.Allowed, validation.Status);
        Assert.Equal(SteamUri, validation.Executable);
        var service = new ApplicationUninstallService(validator, launcher, new(), authority);
        var plan = service.BuildPlan(application);
        Assert.Equal(ApplicationUninstallKind.Steam, plan.Method);
        var confirmed = authority.Issue(ApplicationActionPreviewFactory.Create(plan), new(ConfirmationLevel.Simple, null));
        var result = await service.LaunchOfficialUninstallAsync(application, confirmed, Consent, null, CancellationToken.None);
        var launch = Assert.Single(launcher.Calls);
        Assert.Equal(SteamUri, launch.Executable);
        Assert.Empty(launch.Arguments);
        Assert.True(launch.ShellExecute);
        Assert.Equal("Steam a été ouvert pour désinstaller ce jeu. Suivez l'assistant Steam.", result.Result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StoreInventoryMergesSourcesInEitherOrder(bool storeFirst)
    {
        var parsed = ApplicationWingetReader.Parse("""
            Name           Id           Version   Source
            Exemple-Store  Exemple.App  1.0       msstore
            """);
        Assert.Empty(parsed.Errors);
        var winget = Assert.Single(parsed.Applications);
        Assert.Equal(ApplicationUninstallKind.StoreSettings, winget.UninstallKind);
        var store = Store();
        var merged = Assert.Single(ApplicationInventoryService.Merge(storeFirst ? [store, winget] : [winget, store]));
        Assert.Equal(ApplicationUninstallKind.StorePackage, merged.UninstallKind);
        Assert.Equal(store.StorePackageFullName, merged.StorePackageFullName);
        Assert.Equal(store.Publisher, merged.Publisher);
        Assert.Equal(winget.WingetId, merged.WingetId);
        Assert.Equal(ApplicationInventorySource.Store, merged.Source);
        var classified = new ApplicationRiskClassifier().Classify(merged);
        Assert.True(classified.CanUninstall, classified.RiskReason);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3010)]
    public async Task StoreRefusalIncludesSettingsInSingleAndBatch(int code)
    {
        var expected = $"Windows a refusé le retrait de ce paquet Store (code {code}). Ouvrez Paramètres > Applications > Applications installées pour le désinstaller.";
        var (single, batch) = await Run(Store(), code, "powershell.exe");
        Assert.All(new[] { single, batch }, result =>
        {
            Assert.Equal(expected, result.Result);
            Assert.Contains(expected, result.Errors);
            Assert.Equal(code, result.ExitCode);
            Assert.False(result.WasCancelled);
        });
        foreach (var success in new[] { await Run(Store(), 0, "powershell.exe"),
            await Run(Store() with { UninstallKind = ApplicationUninstallKind.Winget, WingetId = "Exemple.Application" }, 3010, "winget") })
        {
            Assert.Equal("Désinstalleur officiel lancé. Statut final potentiellement géré par l'assistant externe.", success.Single.Result);
            Assert.Equal("Désinstalleur terminé ; restes examinés en lecture seule.", success.Batch.Result);
            Assert.Empty(success.Single.Errors);
            Assert.Empty(success.Batch.Errors);
        }
    }

    private static InstalledApplication Convert(string command) => ApplicationRegistryReader.ConvertEntry(new()
    {
        KeyName = "Steam App 730", DisplayName = "Jeu exemple", UninstallString = command
    }) with { RiskLevel = ApplicationRiskLevel.SafeToUninstall, CanUninstall = true };

    private static InstalledApplication Store() => new()
    {
        Id = "exemple", DisplayName = "Exemple Store", Publisher = "Éditeur Appx",
        StorePackageFullName = "Exemple.Store_1.0.0.0_x64__abcdefghijklm",
        UninstallKind = ApplicationUninstallKind.StorePackage, Source = ApplicationInventorySource.Store,
        CanUninstall = true, RiskLevel = ApplicationRiskLevel.Caution
    };

    private static async Task<(ApplicationUninstallResult Single, ApplicationUninstallResult Batch)> Run(
        InstalledApplication application, int code, string executable)
    {
        var authority = new ConfirmationService(TimeProvider.System);
        var launcher = new Launcher(code);
        var service = new ApplicationUninstallService(new(), launcher, new(), authority);
        var plan = service.BuildPlan(application);
        var single = authority.Issue(ApplicationActionPreviewFactory.Create(plan), new(ConfirmationLevel.Reinforced, null));
        var batch = authority.Issue(ApplicationBatchPreviewFactory.Create([plan]), new(ConfirmationLevel.Reinforced, null));
        var individualResult = await service.LaunchOfficialUninstallAsync(application, single, Consent, null, CancellationToken.None);
        var batchResult = Assert.Single(await service.LaunchBatchAsync([application], batch, Consent, null, CancellationToken.None));
        Assert.Collection(launcher.Calls, call => Assert.Equal(executable, call.Executable),
            call => Assert.Equal(executable, call.Executable));
        return (individualResult, batchResult);
    }

    private sealed class Launcher(int? code) : IApplicationProcessLauncher
    {
        public List<(string Executable, IReadOnlyList<string> Arguments, bool ShellExecute)> Calls { get; } = [];
        public Task<ApplicationLaunchResult> LaunchAsync(string executable, IReadOnlyList<string> arguments,
            bool useShellExecute, CancellationToken cancellationToken)
        {
            Calls.Add((executable, arguments, useShellExecute));
            return Task.FromResult(new ApplicationLaunchResult(true, code, null));
        }
    }
}
