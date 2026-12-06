using System.Reflection;
using System.Text.Json;
using Virgil.Contracts;
using Virgil.Contracts.Actions;
using Virgil.Core.Actions;
using Virgil.Core.Cleanup;
using Virgil.Core.Processes;
using Virgil.Core.Updates;
using Virgil.ElevatedHelper;
using Virgil.Infrastructure.Windows;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC18CoreTests
{
    private const string Session = "f813d575-a123-4788-b34a-d547c15c5663";
    private const string Package = "Example.Package";
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Point_created_after_the_first_clock_read_is_accepted()
    {
        var commands = new Commands(Read("[]"), Read(""), Read(Points(93)));
        var result = await Ensure(commands, []);
        Assert.True(result.Success);
        Assert.Contains("VIRGIL|restore-point|OK|93", result.Output);
        Assert.Equal(1, commands.Creates);
    }

    [Fact]
    public async Task Point_appearing_on_second_read_is_accepted_with_bounded_delay()
    {
        var commands = new Commands(Read("[]"), Read(""), Read("[]"), Read(Points(93)));
        var delays = new List<TimeSpan>();
        Assert.True((await Ensure(commands, delays)).Success);
        Assert.Equal(1, commands.Creates);
        Assert.Equal(TimeSpan.FromSeconds(2), Assert.Single(delays));
    }

    [Fact]
    public async Task Point_never_visible_after_three_rereads_blocks()
    {
        var commands = new Commands(Read("[]"), Read(""), Read("[]"), Read("[]"), Read("[]"), Read("[]"));
        var delays = new List<TimeSpan>();
        var result = await Ensure(commands, delays);
        Assert.False(result.Success);
        Assert.Contains("point créé mais introuvable à la relecture", result.Output);
        Assert.Contains("creation=0", result.Detail);
        Assert.Equal(5, commands.Reads);
        Assert.Equal(1, commands.Creates);
        Assert.Equal(Enumerable.Repeat(TimeSpan.FromSeconds(2), 3), delays);
    }

    [Fact]
    public async Task Creation_failure_keeps_exit_code_and_error_in_details()
    {
        var commands = new Commands(Read("[]"), new(1, "", "Checkpoint-Computer : la fréquence est limitée |\r\n" + new string('x', 350)), Read("[]"));
        var delays = new List<TimeSpan>();
        var result = await Ensure(commands, delays);
        Assert.False(result.Success);
        Assert.Contains("création refusée (code 1)", result.Output);
        Assert.Contains("creation=1", result.Detail);
        Assert.Contains("la fréquence est limitée", result.Detail);
        Assert.DoesNotContain('|', result.Detail);
        Assert.DoesNotContain('\r', result.Detail);
        Assert.DoesNotContain('\n', result.Detail);
        Assert.InRange(result.Detail.Length, 1, 300);
        Assert.Equal(2, commands.Reads);
        Assert.Empty(delays);
    }

    [Fact]
    public async Task Read_failure_is_distinct_from_creation_failure()
    {
        var commands = new Commands(new ElevatedCommandResult(5, "", "Accès refusé"));
        var result = await Ensure(commands, []);
        Assert.False(result.Success);
        Assert.Contains("lecture impossible (code 5)", result.Output);
        Assert.Contains("lecture=5", result.Detail);
        Assert.Equal(1, commands.Reads);
        Assert.Equal(0, commands.Creates);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Restore_json_with_zero_one_or_many_points_is_read(int count)
    {
        var first = Point(92, "Sauvegarde à conserver", Now.AddMinutes(-2));
        var second = Point(93, "Sauvegarde à réutiliser", Now.AddMinutes(-1));
        var json = count switch
        {
            0 => "[]",
            1 => JsonSerializer.Serialize(second),
            _ => JsonSerializer.Serialize(new[] { first, second })
        };
        var commands = new Commands(Read(json), new(1, "", ""), Read(json));
        var result = await Ensure(commands, []);
        Assert.Equal(count > 0, result.Success);
        if (count > 0) Assert.Contains("Sauvegarde à réutiliser", result.Output);
    }

    [Fact]
    public async Task Null_description_does_not_throw()
    {
        var json = JsonSerializer.Serialize(new[] { Point(93, null, Now.AddMinutes(-1)) });
        var result = await Ensure(new Commands(Read(json), new(1, "", ""), Read(json)), []);
        Assert.True(result.Success);
        Assert.Contains("() réutilisé", result.Output);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, true)]
    public async Task Restore_line_without_Succeeded_does_not_prove_the_point(bool succeeded, bool? verified)
    {
        var backend = new RestoreBackend(succeeded, verified);
        var confirmation = new ConfirmationService(TimeProvider.System);
        var service = new UpdateSequenceService(backend, confirmation);
        UpdateSequenceStep[] steps = [new("defender", "Defender", UpdateComponent.Defender), new("windows", "Windows", UpdateComponent.Windows)];
        var plan = confirmation.Issue(service.CreatePreview(steps), new(ConfirmationLevel.Reinforced, null));
        var result = await service.ExecuteAsync(steps, plan, null, TestContextToken);
        var windows = Assert.Single(result.Steps, step => step.Step.Component == UpdateComponent.Windows);
        Assert.Equal(succeeded, windows.Succeeded);
        Assert.Equal(succeeded, backend.WindowsCalled);
    }

    [Fact]
    public async Task Install_arguments_reuse_detected_id_and_source()
    {
        var runner = new Runner(null);
        var app = Assert.Single(WingetUpgradeParser.ParseJson("""
            [{"Id":"Example.Package","Name":"Example","InstalledVersion":"1.0","Available":"2.0","Source":" msstore "}]
            """).Items);
        await Backend(runner).ExecuteAsync(new("example", "Example", UpdateComponent.Winget, app), TestContextToken);
        var arguments = Assert.Single(runner.Requests, request => request.Arguments[0] == "upgrade").Arguments;
        Assert.Equal(new[] { "upgrade", "--id", Package, "--exact", "--source", "msstore" }, arguments.Take(6));
        var caps = WingetAvailabilityService.GetCapabilities("1.8");
        Assert.Equal(new[] { "upgrade", "--id", Package, "--exact", "--force", "--include-unknown",
            "--include-pinned", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity" },
            WingetUpdateExecutionService.BuildUpgradeArguments(Package, caps));
    }

    [Theory]
    [InlineData("2.0", true, true, "Application mise à jour.")]
    [InlineData("1.0", true, false, "Installation terminée (code 0), mais la version installée (1.0) n'est pas celle attendue (2.0).")]
    [InlineData(null, true, false, "Installation terminée (code 0), mais la version installée n'a pas pu être confirmée.")]
    [InlineData(null, false, true, "Application mise à jour.")]
    public async Task Version_check_confirms_before_success(string? version, bool wired, bool success, string message)
    {
        var runner = new Runner(version);
        var app = new UpdateItem { Id = Package, Name = "Example", InstalledVersion = "1.0", AvailableVersion = "2.0" };
        var backend = Backend(runner, wired);
        var result = await backend.ExecuteAsync(new("example", "Example", UpdateComponent.Winget, app), TestContextToken);
        Assert.Equal(success, result.Succeeded);
        Assert.Contains(message, result.Message);
        if (!wired)
        {
            Assert.DoesNotContain(runner.Requests, request => request.Arguments[0] == "list");
            return;
        }
        var check = Assert.Single(runner.Requests, request => request.Arguments[0] == "list");
        Assert.Equal(new[] { "list", "--id", Package, "--exact", "--disable-interactivity" }, check.Arguments);
        Assert.Equal(TimeSpan.FromSeconds(60), check.Timeout);
    }

    [Fact]
    public void Winget_0x8A150014_has_its_own_message()
    {
        var result = WingetExitCodeMessages.Describe(unchecked((int)0x8A150014), "Microsoft.PowerShell", "PowerShell 7", "pwsh");
        Assert.False(result.AlreadyCurrent);
        Assert.Equal("Mise à jour non terminée : paquet introuvable dans cette source (code 0x8A150014). Relancez l'analyse.", result.Message);
    }

    [Fact]
    public void Source_name_with_unsafe_characters_is_ignored()
    {
        var caps = WingetAvailabilityService.GetCapabilities("1.8");
        var builder = typeof(WingetUpdateExecutionService).GetMethod(nameof(WingetUpdateExecutionService.BuildUpgradeArguments),
            [typeof(string), typeof(WingetCapabilities), typeof(string)]);
        Assert.NotNull(builder);
        var arguments = Assert.IsAssignableFrom<IReadOnlyList<string>>(builder.Invoke(null, [Package, caps, "a b;c"]));
        Assert.DoesNotContain("--source", arguments);
    }

    [Fact]
    public void Leftover_scan_and_executor_agree_on_every_file()
    {
        using var disk = new RemnantDisk("AppData", "iconcache_32.db", "Desktop/x.lnk", "a.zip",
            "network/f.bin", "cache/f.bin", "f.png", "f.tmp");
        var preview = Assert.Single(disk.Scan());
        Assert.Equal(7, preview.Candidates.Count);
        var classifier = new CleanupSafetyClassifier();
        Assert.All(preview.Candidates, file => Assert.Equal(
            classifier.CanDeleteCandidate(preview.Definition, file.FullPath, out _), file.IsEligible));
    }

    [Theory]
    [InlineData("Program Files", true)]
    [InlineData("Program Files (x86)", true)]
    [InlineData("ProgramData", true)]
    [InlineData("AppData", false)]
    public void Program_files_and_programdata_remnants_are_kept_with_admin_reason(string folder, bool restricted)
    {
        using var disk = new RemnantDisk(folder, "f.tmp", "g.tmp");
        var preview = Assert.Single(disk.Scan());
        Assert.Equal(!restricted, CleanupSelectionPolicy.CanSelect(preview));
        Assert.Equal(restricted ? 0 : 2, preview.EligibleFileCount);
        Assert.All(preview.Candidates, file =>
        {
            Assert.Equal(!restricted, file.IsEligible);
            Assert.Equal(restricted ? "Conservé : droits administrateur requis." : null, file.ExclusionReason);
        });
    }

    [Fact, Trait("Category", "Windows")]
    public async Task Deleted_remnant_folder_does_not_come_back()
    {
        using var disk = new RemnantDisk("AppData", "f.tmp");
        var preview = Assert.Single(disk.Scan());
        Assert.True(CleanupSelectionPolicy.CanSelect(preview));
        var confirmation = new ConfirmationService(TimeProvider.System);
        var plan = confirmation.Issue(CleanupSelectionAction.CreatePreview([preview]), new(ConfirmationLevel.Reinforced, null));
        var execution = new CleanupExecutionService(new CleanupDisk(), confirmation, () => Now,
            personal: new PersonalFolderPolicy(new NoKnownFolders()));
        var result = await execution.ExecuteSelectionAsync([preview], plan, null, TestContextToken);
        Assert.False(result.WasRefused, result.RefusalReason);
        Assert.Equal(1, Assert.Single(result.Steps).DeletedFiles);
        Assert.False(Directory.Exists(disk.Root));
        Assert.Empty(disk.Scan());
    }

    private static CancellationToken TestContextToken => default;
    private static ElevatedCommandResult Read(string json) => new(0, json, "");
    private static object Point(int number, string? description, DateTimeOffset creation) =>
        new { SequenceNumber = number, Description = description, CreationTime = creation };
    private static string Points(int number) =>
        JsonSerializer.Serialize(new[] { Point(number, "Virgil mises à jour " + Session, Now.AddSeconds(30)) });

    // The test-first commit also compiles against the pre-C18 signature.
    private static async Task<(bool Success, string Output, string Detail)> Ensure(Commands commands, List<TimeSpan> delays)
    {
        var request = new ElevatedInterventionRequest { ActionId = InterventionId.PrepareMicrosoftUpdates, RestoreSessionId = Session };
        var method = typeof(UpdateRestorePoint).GetMethod("EnsureAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        var clock = new AdvancingClock();
        Func<TimeSpan, CancellationToken, Task> delay = (duration, _) =>
        {
            delays.Add(duration);
            return Task.CompletedTask;
        };
        object?[] before = [request, commands, TestContextToken, null, clock];
        var task = method.Invoke(null, method.GetParameters().Length == 5 ? before : [.. before, delay]);
        if (task is Task<(bool Success, string Output)> old)
        {
            var result = await old;
            return (result.Success, result.Output, "");
        }
        return await Assert.IsType<Task<(bool, string, string)>>(task);
    }

    private static WindowsUpdateSequenceBackend Backend(Runner runner, bool wired = false)
    {
        var availability = new WingetAvailabilityService(runner, ["winget.exe"]);
        if (!wired) return new(runner, null!, null!, () => "", availability);
        var verifier = Assert.IsAssignableFrom<Type>(typeof(WingetUpdateExecutionService).Assembly
            .GetType("Virgil.Core.Updates.WingetInstalledVersionCheck"));
        Func<ProcessRunRequest, CancellationToken, Task<ProcessRunResult>> readList = runner.RunAsync;
        return Assert.IsType<WindowsUpdateSequenceBackend>(Activator.CreateInstance(typeof(WindowsUpdateSequenceBackend),
            runner, null, null, (Func<string>)(() => ""), availability, null, null, Activator.CreateInstance(verifier, readList)));
    }

    private sealed class AdvancingClock : TimeProvider
    {
        private DateTimeOffset _time = Now;
        public override DateTimeOffset GetUtcNow()
        {
            var time = _time;
            _time = _time.AddMinutes(1);
            return time;
        }
    }

    private sealed class Commands(params ElevatedCommandResult[] responses) : IElevatedCommandRunner
    {
        private readonly Queue<ElevatedCommandResult> _responses = new(responses);
        public int Reads { get; private set; }
        public int Creates { get; private set; }

        public Task<ElevatedCommandResult> RunAsync(ElevatedCommandSpec command)
        {
            if (command.Arguments.Last() == UpdateRestorePoint.ReadScript) Reads++;
            else if (command.Arguments.Last().Contains("Checkpoint-Computer", StringComparison.Ordinal)) Creates++;
            else throw new InvalidOperationException("Commande inattendue.");
            return Task.FromResult(_responses.Dequeue());
        }
    }

    private sealed class RestoreBackend(bool succeeded, bool? verified) : IUpdateSequenceBackend
    {
        public bool WindowsCalled { get; private set; }
        public Task<UpdateSequenceStepResult> ExecuteAsync(UpdateSequenceStep step, CancellationToken token)
        {
            WindowsCalled |= step.Component == UpdateComponent.Windows;
            return Task.FromResult(new UpdateSequenceStepResult(step, true, false, step.Title));
        }
        public async Task<IReadOnlyList<UpdateSequenceStepResult>> ExecuteGroupAsync(
            IReadOnlyList<UpdateSequenceStep> steps, CancellationToken token)
        {
            var results = new List<UpdateSequenceStepResult>();
            if (steps.Any(step => step.Component == UpdateComponent.Defender))
                results.Add(new(new("restore", "Restauration", UpdateComponent.Restore), succeeded, false, "Restauration")
                    { RestorePointVerified = verified });
            foreach (var step in steps) results.Add(await ExecuteAsync(step, token));
            return results;
        }
    }

    private sealed class Runner(string? version) : IProcessRunner
    {
        public List<ProcessRunRequest> Requests { get; } = [];
        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken token)
        {
            Requests.Add(request);
            var output = request.Arguments[0] switch
            {
                "--version" => "v1.8.0",
                "list" when version is not null => $"{"Nom",-12}{"ID",-22}{"Version",-8}Source\n" + new string('-', 60)
                    + $"\n{"Example",-12}{Package,-22}{version,-8}winget",
                _ => ""
            };
            return Task.FromResult(new ProcessRunResult(0, output, ""));
        }

        public Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken token) =>
            throw new InvalidOperationException("Lancement inattendu.");
    }

    private sealed class NoKnownFolders : IKnownFoldersProvider
    {
        public IReadOnlyList<KnownFolderPath> GetFolders() => [];
    }

    private sealed class RemnantDisk : IDisposable
    {
        private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("Virgil-C18-");
        public string Allowed { get; }
        public string Root { get; }

        public RemnantDisk(string folder, params string[] paths)
        {
            Allowed = Path.Combine(_temp.FullName, folder);
            Root = Path.Combine(Allowed, "ExampleApp");
            foreach (var relative in paths)
            {
                var file = Path.Combine(Root, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, "cache");
                File.SetLastWriteTimeUtc(file, Now.AddMinutes(-1).UtcDateTime);
            }
        }

        public IReadOnlyList<CleanupZonePreview> Scan()
        {
            var files = Directory.Exists(Root) ? new DirectoryInfo(Root).EnumerateFiles("*", SearchOption.AllDirectories)
                .Select(file => new FootprintFile(file.FullName, file.Length, file.LastWriteTimeUtc)).ToArray() : [];
            return new LeftoverAnalyzer().Analyze(new([], [], [new("ExampleApp", Root, Allowed, files, [], Now)]), Now);
        }

        public void Dispose() => _temp.Delete(recursive: true);
    }
}
