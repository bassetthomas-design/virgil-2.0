using System.IO;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using Virgil.App.Hosting;
using Virgil.App.ViewModels;
using Virgil.Contracts.Diagnostic;
using Virgil.Core.Diagnostic;
using Virgil.Infrastructure.Windows.Diagnostic;
using Xunit;

namespace Virgil.Tests;

public sealed class LotDG1DiagnosticSensorTests
{
    private static readonly string[] CpuLines =
    [
        "Charge totale : 25 %", "Fréquence actuelle : 2000 MHz", "Fréquence nominale : 3000 MHz",
        "Température : 40 °C", "Cœur logique 1 : 25 %"
    ];
    private static readonly string[] UnavailableSensors =
    [
        "Capteurs matériels (lecture seule)", "Batterie : Non disponible", "Santé des disques : Non disponible",
        "Température de la zone thermique : Non disponible"
    ];
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Published_reading_keeps_sensor_lines_separate_from_cpu_lines()
    {
        var probe = new SensorProbe(_ => Task.FromResult(new HardwareSensorRaw(
            new(true, 1, 8, 85), new(50_000, 44_000), [new(0, true, true, false)], new([3182]))));
        var vm = CreateViewModel(probe);
        var cpuDetailsChanged = false;
        var sensorDetailsChanged = false;
        vm.PropertyChanged += (_, args) =>
        {
            cpuDetailsChanged |= args.PropertyName == nameof(vm.CpuDetails);
            sensorDetailsChanged |= args.PropertyName == nameof(vm.SensorDetails);
        };

        vm.SetPresentation(true, false);
        await vm.PresentationTask.WaitAsync(TestTimeout);

        Assert.True(cpuDetailsChanged);
        Assert.True(sensorDetailsChanged);
        Assert.Equal(CpuLines, vm.CpuDetails);
        Assert.Equal(new[]
        {
            "Capteurs matériels (lecture seule)", "Batterie : 85 %", "Alimentation : sur secteur",
            "État de la batterie : en charge", "Usure de la batterie : 12 %", "Santé du disque 0 : OK",
            "Température de la zone thermique : 45 °C"
        }, vm.SensorDetails);
        vm.SetPresentation(false, false);
    }

    [Fact]
    public async Task A_probe_exception_preserves_the_measurement_and_status()
    {
        var failed = CreateViewModel(new SensorProbe(_ => Task.FromException<HardwareSensorRaw>(new InvalidOperationException())));
        var baseline = CreateViewModel();
        failed.SetPresentation(true, false);
        baseline.SetPresentation(true, false);
        await Task.WhenAll(failed.PresentationTask, baseline.PresentationTask).WaitAsync(TestTimeout);

        Assert.NotNull(failed.Snapshot);
        Assert.Equal(baseline.Status, failed.Status);
        Assert.Equal(baseline.Health, failed.Health);
        Assert.Equal(CpuLines, failed.CpuDetails);
        Assert.Equal(UnavailableSensors, failed.SensorDetails);
        failed.SetPresentation(false, false);
        baseline.SetPresentation(false, false);
    }

    [Fact]
    public async Task Without_a_probe_the_existing_constructor_shows_fallbacks_after_the_first_reading()
    {
        var vm = CreateViewModel();
        Assert.Empty(vm.CpuDetails);
        Assert.Empty(vm.SensorDetails);

        vm.SetPresentation(true, false);
        await vm.PresentationTask.WaitAsync(TestTimeout);

        Assert.NotNull(vm.Snapshot);
        Assert.Equal(CpuLines, vm.CpuDetails);
        Assert.Equal(UnavailableSensors, vm.SensorDetails);
        vm.SetPresentation(false, false);
    }

    [Fact]
    public async Task Cancelling_during_sensor_reading_publishes_no_partial_measurement()
    {
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = CreateViewModel(new SensorProbe(async token =>
        {
            entered.SetResult(token);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException();
        }));

        vm.SetPresentation(true, false);
        var sensorToken = await entered.Task.WaitAsync(TestTimeout);
        Assert.Empty(vm.CpuDetails);
        vm.Operation.CancelCommand.Execute(null);
        await vm.PresentationTask.WaitAsync(TestTimeout);

        Assert.True(sensorToken.IsCancellationRequested);
        Assert.Equal("Actualisation annulée. Aucun résultat partiel publié.", vm.Status);
        Assert.Null(vm.Snapshot);
        Assert.Empty(vm.CpuDetails);
        Assert.False(vm.IsRefreshing);
        vm.SetPresentation(false, false);
    }

    [Fact]
    public void Processor_tab_keeps_its_binding_and_the_existing_tab_order()
    {
        var root = TestRepositoryRoot.FindRepositoryRoot();
        var view = XDocument.Load(Path.Combine(root, "src/Virgil.App/Views/DiagnosticView.xaml"));
        var tabControl = Assert.Single(view.Descendants(), element => element.Name.LocalName == "TabControl");
        var tabs = tabControl.Elements().Where(element => element.Name.LocalName == "TabItem").ToArray();

        Assert.Equal(new[]
        {
            "Processeur", "Mémoire", "Disques", "Réseau", "Carte graphique", "Démarrage",
            "Signaux indisponibles — non mesurés ou lectures en échec"
        }, tabs.Select(tab => (string?)tab.Attribute("Header")));
        Assert.Contains(tabs[0].Descendants(), element => (string?)element.Attribute("ItemsSource") == "{Binding CpuDetails}");
    }

    [Fact]
    public void Composition_registers_the_windows_probe_and_passes_it_to_diagnostic()
    {
        var root = TestRepositoryRoot.FindRepositoryRoot();
        var composition = File.ReadAllText(Path.Combine(root, "src/Virgil.App/Hosting/ServiceCollectionExtensions.cs"));
        const string factory = "services.AddSingleton<DiagnosticViewModel>(sp => new DiagnosticViewModel(";

        Assert.Contains("services.AddSingleton<IHardwareSensorProbe>(_ => new WindowsHardwareSensorProbe());", composition);
        Assert.Contains(factory, composition);
        var start = composition.IndexOf(factory, StringComparison.Ordinal);
        var end = composition.IndexOf("));", start, StringComparison.Ordinal);
        Assert.Contains("sp.GetRequiredService<IHardwareSensorProbe>()", composition[start..(end + 3)]);

        var services = new ServiceCollection().AddVirgilServices().AddVirgilViews();
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        var probe = Assert.IsType<WindowsHardwareSensorProbe>(provider.GetRequiredService<IHardwareSensorProbe>());
        Assert.Same(probe, provider.GetRequiredService<IHardwareSensorProbe>());
        Assert.NotNull(provider.GetRequiredService<DiagnosticViewModel>());
    }

    private static DiagnosticViewModel CreateViewModel(IHardwareSensorProbe? probe = null)
    {
        var clock = new LotFSpeechTests.Clock();
        var module = new DiagnosticModule(new DiagnosticSampler(new DiagnosticSource(), clock));
        return probe is null ? new DiagnosticViewModel(module, clock) : new DiagnosticViewModel(module, clock, sensors: probe);
    }

    private sealed class SensorProbe(Func<CancellationToken, Task<HardwareSensorRaw>> read) : IHardwareSensorProbe
    {
        public Task<HardwareSensorRaw> ReadAsync(CancellationToken cancellationToken) => read(cancellationToken);
    }

    private sealed class DiagnosticSource : IDiagnosticSource
    {
        public Task<DiagnosticReading> ReadAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var value = DiagnosticValue<double>.Available(25);
            var gauge = new DiagnosticCounter(value, value, DiagnosticCounterKind.Gauge);
            var cpu = new RawCpu(gauge, [gauge], DiagnosticValue<double>.Available(2000),
                DiagnosticValue<double>.Available(3000), DiagnosticValue<double>.Available(40));
            var memory = new MemoryDiagnostic(value, value, value, value, value, value);
            return Task.FromResult(new DiagnosticReading(cpu, memory, [], [], [], []));
        }
    }
}
