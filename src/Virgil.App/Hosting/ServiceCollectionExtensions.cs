using Virgil.App.Controls;
using Virgil.Core.Status;
using Virgil.Core.Network;
using Virgil.Infrastructure.Windows.Network;
using Virgil.Core.Startup;
using Virgil.Infrastructure.Windows.Startup;
using Virgil.Core.Releases;
using Virgil.Infrastructure.Releases;
using Virgil.Core.Diagnostic;
using Virgil.Infrastructure.Windows.Diagnostic;
using Virgil.Core.Actions;
using System.IO;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Net.NetworkInformation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Virgil.App.Views;
using Virgil.App.Services;
using Virgil.App.ViewModels;
using Virgil.Core.Applications;
using Virgil.Core.Cleanup;
using Virgil.Core.Interventions;
using Virgil.Core.LocalAi;
using Virgil.Core.Processes;
using Virgil.Core.Reports;
using Virgil.Core.Resources;
using Virgil.Core.Scanning;
using Virgil.Core.Updates;
using Virgil.Infrastructure.LocalAi;
using Virgil.Infrastructure.Storage;

namespace Virgil.App.Hosting;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddVirgilDiagnostics(this IServiceCollection services,
        Virgil.Infrastructure.Storage.VirgilPaths paths, Virgil.Core.Settings.ISettingsService settings,
        System.Windows.Threading.Dispatcher dispatcher, ExceptionReporter? reporter = null)
    {
        services.AddLogging();
        services.AddSingleton<VirgilReleaseChecker>(sp => new VirgilReleaseChecker(sp.GetRequiredService<IVirgilReleaseSource>(),
            sp.GetRequiredService<ApplicationVersionService>(), sp.GetRequiredService<Virgil.Core.Settings.ISettingsService>(), sp.GetRequiredService<TimeProvider>()));

        services.AddSingleton(paths);
        services.AddSingleton<Virgil.Core.Settings.ISettingsService>(settings);
        services.AddSingleton<IUserNotifier>(sp => new MessageBoxUserNotifier(
            sp.GetRequiredService<Virgil.Infrastructure.Storage.VirgilPaths>(), dispatcher));
        if (reporter is null) services.AddSingleton<ExceptionReporter>();
        else services.AddSingleton(reporter);
        return services;
    }

    public static IServiceCollection AddVirgilServices(this IServiceCollection services)
    {
        services.AddVirgilConfirmation();
        services.AddSingleton<ISystemStatusStore>(_ => new SystemStatusStore());
        services.AddTransient<INetworkStatusReader>(_ => new WindowsNetworkStatusReader());
        services.AddTransient<IConnectionStatusProbe>(sp => new WindowsConnectionSecurityProbe(sp.GetRequiredService<System.Net.Http.HttpClient>()));
        services.AddSingleton<IConnectionStatusStore>(sp => new ConnectionStatusStore(sp.GetRequiredService<IConnectionStatusProbe>(), sp.GetRequiredService<TimeProvider>()));
        services.AddTransient<IStartupApprovalStore>(sp => new WindowsStartupApprovalStore(sp.GetRequiredService<ElevatedHelperClient>()));
        services.AddTransient<IStartupRestorePointService>(sp => new WindowsStartupRestorePointService(sp.GetRequiredService<IInterventionElevatedHelperClient>()));
        services.AddTransient<StartupChangeService>(sp => new StartupChangeService(sp.GetRequiredService<IStartupApprovalStore>(), sp.GetRequiredService<IStartupRestorePointService>(), sp.GetRequiredService<IConfirmedPlanGate>()));
        services.AddTransient<IStartupInventorySource>(_ => new WindowsStartupInventorySource());
        services.AddSingleton<System.Net.Http.HttpClient>(_ => new System.Net.Http.HttpClient(
            new System.Net.Http.SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ActivityHeadersPropagator = null })
            { Timeout = TimeSpan.FromSeconds(8) });
        services.AddSingleton<IVirgilReleaseSource>(sp => new GitHubVirgilReleaseSource(sp.GetRequiredService<System.Net.Http.HttpClient>()));
        services.AddSingleton<IApplicationVersionSource>(_ => new AssemblyApplicationVersionSource(typeof(App).Assembly));
        services.AddSingleton<ApplicationVersionService>(sp => new ApplicationVersionService(sp.GetRequiredService<IApplicationVersionSource>()));
        services.AddTransient<IWindowsVersionSource>(_ => new EnvironmentWindowsVersionSource());
        services.AddSingleton<IDiagnosticSource>(_ => new WindowsDiagnosticSource());
        services.AddSingleton<DiagnosticSampler>(sp => new DiagnosticSampler(sp.GetRequiredService<IDiagnosticSource>(), sp.GetRequiredService<TimeProvider>()));
        services.AddTransient<IDiagnosticSignalSource>(sp => new WindowsDiagnosticSignals(sp.GetRequiredService<ProcessProtectionPolicy>()));
        services.AddTransient<DiagnosticModule>(sp => new DiagnosticModule(sp.GetRequiredService<DiagnosticSampler>(),
            sp.GetRequiredService<IDiagnosticSignalSource>(), sp.GetRequiredService<IProcessActionService>(), sp.GetRequiredService<IConfirmedPlanGate>(),
            updatesDetected: () => sp.GetRequiredService<ISystemStatusStore>().LastDetectedUpdates is { Value: > 0 }));
        services.AddTransient<IMaintenanceModule>(sp => sp.GetRequiredService<DiagnosticModule>());
        services.AddSingleton<IProcessRunner>(_ => new Virgil.Infrastructure.Processes.ProcessRunner());

        services.AddTransient<IInterventionCatalog>(_ => new InterventionCatalog());
        services.AddTransient<IExplorerRestarter>(sp => new ExplorerRestarter(
            Process.GetProcessesByName, sp.GetRequiredService<IProcessRunner>(),
            cacheDirectory: ExplorerRestarter.DefaultIconCacheDirectory,
            deleteFile: ExplorerRestarter.DeleteIconCacheFile));
        services.AddTransient<IElevatedProcessLauncher>(sp => new ElevatedProcessLauncher(sp.GetRequiredService<IProcessRunner>()));
        services.AddTransient<IElevatedProtocolRoot>(_ => new Virgil.Infrastructure.Windows.ElevatedProtocolRoot());
        services.AddTransient<IElevatedProtocolFiles>(_ => new Virgil.Infrastructure.Windows.ElevatedProtocolFiles());
        services.AddTransient<ElevatedHelperRequestStore>(sp => new ElevatedHelperRequestStore(
            () => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            sp.GetRequiredService<IElevatedProtocolRoot>(), sp.GetRequiredService<IElevatedProtocolFiles>(),
            () => System.Security.Cryptography.RandomNumberGenerator.GetBytes(16), () => DateTimeOffset.UtcNow));
        services.AddTransient<ElevatedHelperClient>(sp => new ElevatedHelperClient(
            sp.GetRequiredService<ElevatedHelperRequestStore>(), sp.GetRequiredService<IElevatedProcessLauncher>(),
            () => Path.Combine(AppContext.BaseDirectory, "Virgil.ElevatedHelper.exe")));
        services.AddTransient<IInterventionElevatedHelperClient>(sp => sp.GetRequiredService<ElevatedHelperClient>());
        services.AddTransient<IInterventionDiagnosticService>(sp => new InterventionDiagnosticService(
            sp.GetRequiredService<IInterventionCatalog>(), File.Exists, () => Environment.SystemDirectory,
            Process.GetProcessesByName, NetworkInterface.GetAllNetworkInterfaces));
        services.AddTransient<IInterventionExecutionService>(sp => new InterventionExecutionService(
            sp.GetRequiredService<IInterventionElevatedHelperClient>(), sp.GetRequiredService<IExplorerRestarter>(),
            sp.GetRequiredService<IConfirmedPlanGate>()));
        services.AddTransient<InterventionReportBuilder>(_ => new InterventionReportBuilder());

        services.AddTransient<WingetAvailabilityService>(sp => new WingetAvailabilityService(sp.GetRequiredService<IProcessRunner>()));
        services.AddTransient<UpdateRiskClassifier>(_ => new UpdateRiskClassifier());
        services.AddTransient<IPendingRebootProbe>(_ => new Virgil.Infrastructure.Windows.RegistryPendingRebootProbe());
        services.AddTransient<IWindowsUpdateReader>(sp => new Virgil.Infrastructure.Windows.WindowsUpdateReader(sp.GetRequiredService<IProcessRunner>()));
        services.AddTransient<WindowsUpdateStatusService>(sp => new WindowsUpdateStatusService(
            sp.GetRequiredService<IPendingRebootProbe>(), sp.GetRequiredService<IWindowsUpdateReader>()));
        services.AddTransient<DriverInformationService>(sp => new DriverInformationService(sp.GetRequiredService<IProcessRunner>()));
        services.AddTransient<IUpdateScanService>(sp => new WingetUpdateScanService(
            sp.GetRequiredService<WingetAvailabilityService>(), sp.GetRequiredService<IProcessRunner>(),
            sp.GetRequiredService<UpdateRiskClassifier>(), sp.GetRequiredService<WindowsUpdateStatusService>(),
            sp.GetRequiredService<DriverInformationService>()));
        services.AddTransient<IWingetClientModuleInstaller>(sp => new Virgil.Infrastructure.Windows.WingetClientModuleInstaller(
            sp.GetRequiredService<IProcessRunner>()));
        services.AddTransient<WingetClientModuleService>(sp => new WingetClientModuleService(
            sp.GetRequiredService<IWingetClientModuleInstaller>(), sp.GetRequiredService<IConfirmedPlanGate>()));
        services.AddTransient<WingetInstalledVersionCheck>(sp =>
            new WingetInstalledVersionCheck(sp.GetRequiredService<IProcessRunner>()));
        services.AddTransient<IUpdateSequenceBackend>(sp => new Virgil.Infrastructure.Windows.WindowsUpdateSequenceBackend(
            sp.GetRequiredService<IProcessRunner>(), sp.GetRequiredService<ElevatedHelperRequestStore>(),
            sp.GetRequiredService<IElevatedProcessLauncher>(), () => Path.Combine(AppContext.BaseDirectory, "Virgil.ElevatedHelper.exe"),
            versionCheck: sp.GetRequiredService<WingetInstalledVersionCheck>()));
        services.AddTransient<ILauncherShutdownBackend>(sp => new Virgil.Infrastructure.Windows.WindowsLauncherShutdownBackend(sp.GetRequiredService<IProcessRunner>()));
        services.AddTransient<LauncherShutdownPolicy>(sp => new LauncherShutdownPolicy(sp.GetRequiredService<ILauncherShutdownBackend>(), sp.GetRequiredService<TimeProvider>()));
        services.AddTransient<IUpdateSequenceService>(sp => new UpdateSequenceService(
            sp.GetRequiredService<IUpdateSequenceBackend>(), sp.GetRequiredService<IConfirmedPlanGate>(), sp.GetRequiredService<IPendingRebootProbe>(), sp.GetRequiredService<LauncherShutdownPolicy>()));
        services.AddTransient<IUpdateExecutionService>(sp => new WingetUpdateExecutionService(
            sp.GetRequiredService<WingetAvailabilityService>(), sp.GetRequiredService<IProcessRunner>(),
            sp.GetRequiredService<IConfirmedPlanGate>(), sp.GetRequiredService<WingetInstalledVersionCheck>()));

        services.AddTransient<IApplicationInventoryService>(sp => new ApplicationInventoryService(
            [new ApplicationRegistryReader(), new ApplicationWingetReader(sp.GetRequiredService<IProcessRunner>()),
                new ApplicationStoreReader(sp.GetRequiredService<IProcessRunner>())],
            new ApplicationRiskClassifier(), new ApplicationIconExtractor()));
        services.AddTransient<IApplicationProcessLauncher>(sp => new ShellApplicationProcessLauncher(sp.GetRequiredService<IProcessRunner>()));
        services.AddTransient<ApplicationUninstallService>(sp => new ApplicationUninstallService(
            new ApplicationUninstallCommandValidator(), sp.GetRequiredService<IApplicationProcessLauncher>(),
            new ApplicationRemnantScanner(), new ApplicationUninstallConfirmationPolicy(),
            sp.GetRequiredService<IConfirmedPlanGate>()));

        services.AddTransient<IProcessRuntime>(sp => new ProcessRuntime(sp.GetRequiredService<IProcessRunner>()));
        services.AddTransient<ProcessProtectionPolicy>(_ => new ProcessProtectionPolicy(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32"), Environment.ProcessId));
        services.AddTransient<IProcessInspectionService>(sp => new ProcessInspectionService(
            new ProcessSnapshotProvider(), sp.GetRequiredService<ProcessProtectionPolicy>(), Environment.ProcessorCount));
        services.AddTransient<ResourceRecommendationService>(_ => new ResourceRecommendationService());
        services.AddTransient<IResourceMonitoringService>(_ => new ResourceMonitoringService());
        services.AddTransient<IProcessActionService>(sp => new ProcessActionService(
            sp.GetRequiredService<IProcessRuntime>(), sp.GetRequiredService<ProcessProtectionPolicy>(),
            sp.GetRequiredService<IExplorerRestarter>(), sp.GetRequiredService<IInterventionCatalog>(), () => DateTimeOffset.Now,
            sp.GetRequiredService<IConfirmedPlanGate>()));
        services.AddTransient<ResourceReportBuilder>(_ => new ResourceReportBuilder());

        services.AddTransient<IKnownFoldersProvider>(_ => new Virgil.Infrastructure.Windows.KnownFoldersProvider());
        services.AddTransient<PersonalFolderPolicy>(sp => new PersonalFolderPolicy(sp.GetRequiredService<IKnownFoldersProvider>()));
        services.AddTransient<IDownloadsSource>(_ => new Virgil.Infrastructure.Windows.DownloadsSource());
        services.AddTransient<Virgil.Infrastructure.Windows.IFootprintRegistry>(_ => new Virgil.Infrastructure.Windows.WindowsFootprintRegistry());
        services.AddTransient<Virgil.Infrastructure.Windows.IFootprintProcessPaths>(_ => new Virgil.Infrastructure.Windows.WindowsFootprintProcessPaths());
        services.AddTransient(_ => Virgil.Infrastructure.Windows.FootprintFileRoots.Windows());
        services.AddTransient<ISoftwareFootprintSource>(sp => new Virgil.Infrastructure.Windows.SoftwareFootprintSource(
            sp.GetRequiredService<IKnownFoldersProvider>(), sp.GetRequiredService<IProcessRunner>(),
            sp.GetRequiredService<Virgil.Infrastructure.Windows.IFootprintRegistry>(),
            sp.GetRequiredService<Virgil.Infrastructure.Windows.FootprintFileRoots>(),
            sp.GetRequiredService<Virgil.Infrastructure.Windows.IFootprintProcessPaths>()));
        services.AddTransient<IWindowsOldSource>(_ => new Virgil.Infrastructure.Windows.WindowsOldSource());
        services.AddTransient<LeftoverAnalyzer>(_ => new LeftoverAnalyzer());
        services.AddTransient<AdditionalCleanupScanner>(sp => new AdditionalCleanupScanner(
            sp.GetRequiredService<IKnownFoldersProvider>(), sp.GetRequiredService<IDownloadsSource>(),
            sp.GetRequiredService<ISoftwareFootprintSource>(), sp.GetRequiredService<LeftoverAnalyzer>(),
            sp.GetRequiredService<PersonalFolderPolicy>(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<IWindowsOldSource>()));
        services.AddTransient<CleanupSafetyClassifier>(_ => new CleanupSafetyClassifier());
        services.AddTransient<IRecycleBinService>(_ => new Virgil.Infrastructure.Windows.WindowsRecycleBinService());
        services.AddTransient<CleanupPreviewService>(sp => new CleanupPreviewService(
            CleanupZoneCatalog.CreateDefault(), () => DateTimeOffset.Now,
            sp.GetRequiredService<CleanupSafetyClassifier>(), sp.GetRequiredService<IRecycleBinService>()));
        services.AddTransient<ICleanupService>(sp => sp.GetRequiredService<CleanupPreviewService>());
        services.AddTransient<ICleanupPreviewService>(sp => sp.GetRequiredService<CleanupPreviewService>());
        services.AddSingleton<IQuarantineStore>(sp => new Virgil.Infrastructure.Windows.QuarantineStore(log:
            message => sp.GetService<ILogger<Virgil.Infrastructure.Windows.QuarantineStore>>()?.LogInformation("{QuarantineEvent}", message)));
        services.AddTransient<QuarantineService>(sp => new QuarantineService(sp.GetRequiredService<IQuarantineStore>(),
            sp.GetRequiredService<IConfirmedPlanGate>(), sp.GetRequiredService<TimeProvider>()));
        services.AddTransient<ICleanupDisk>(_ => new Virgil.Infrastructure.Windows.CleanupDisk());
        services.AddTransient<ISystemCleanupService>(sp => new Virgil.Infrastructure.Windows.WindowsSystemCleanupService(
            sp.GetRequiredService<IInterventionElevatedHelperClient>()));
        services.AddTransient<ICleanupExecutionService>(sp => new CleanupExecutionService(
            sp.GetRequiredService<ICleanupDisk>(), sp.GetRequiredService<IConfirmedPlanGate>(), () => DateTimeOffset.Now, sp.GetRequiredService<IRecycleBinService>(), sp.GetRequiredService<CleanupSafetyClassifier>(),
            sp.GetRequiredService<PersonalFolderPolicy>(), systemCleanup: sp.GetRequiredService<ISystemCleanupService>()));
        services.AddTransient<CleanupStorageAnalyzer>(_ => new CleanupStorageAnalyzer(Array.Empty<string>()));
        services.AddTransient<CleanupAnalyzer>(sp => new CleanupAnalyzer(
            sp.GetRequiredService<ICleanupPreviewService>(), sp.GetRequiredService<CleanupStorageAnalyzer>()));
        services.AddTransient<CleanupMaintenanceModule>(sp => new CleanupMaintenanceModule(
            sp.GetRequiredService<CleanupAnalyzer>(), sp.GetRequiredService<ICleanupExecutionService>(),
            () => sp.GetService<Virgil.Core.Settings.ISettingsService>()?.Current.QuarantineRetentionDays ?? 7,
            sp.GetRequiredService<AdditionalCleanupScanner>(), sp.GetRequiredService<PersonalFolderPolicy>()));
        services.AddTransient<ICleanupEstimateService>(sp => new CleanupEstimateService(sp.GetRequiredService<CleanupMaintenanceModule>()));
        services.AddTransient<IMaintenanceModule>(sp => sp.GetRequiredService<CleanupMaintenanceModule>());
        services.AddTransient<CleanupPermissionRepairService>(_ => new CleanupPermissionRepairService());

        services.AddTransient<IReportSanitizer>(_ => new ReportSanitizer(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        services.AddTransient<IReportHistoryService>(sp => new ReportHistoryService(
            new ApplicationDataReportStorageRootProvider(), sp.GetRequiredService<IReportSanitizer>()));
        services.AddTransient<IReportExportService>(sp => new ReportExportService(sp.GetRequiredService<IReportSanitizer>()));
        services.AddTransient<ISystemScanService>(sp => new SystemScanService(
            sp.GetRequiredService<ICleanupService>(), sp.GetRequiredService<IUpdateScanService>(),
            sp.GetRequiredService<IInterventionDiagnosticService>(), sp.GetRequiredService<IResourceMonitoringService>(),
            sp.GetRequiredService<IApplicationInventoryService>(), sp.GetRequiredService<ICleanupEstimateService>(), sp.GetRequiredService<ISystemStatusStore>()));
        return services;
    }

    public static IServiceCollection AddVirgilViews(this IServiceCollection services)
    {
        services.TryAddSingleton<VirgilPaths>();
        services.TryAddSingleton<Virgil.Core.Settings.ISettingsService>(sp =>
            new Virgil.Infrastructure.Settings.JsonSettingsService(sp.GetRequiredService<VirgilPaths>()));
        services.AddSingleton<JsonLocalAiSettingsStore>();
        services.AddSingleton<ILocalAiCoordinator>(sp =>
        {
            var coordinator = new LocalAiCoordinator(
                sp.GetRequiredService<JsonLocalAiSettingsStore>(),
                sp.GetRequiredService<IReportHistoryService>(),
                () => sp.GetRequiredService<Virgil.Core.Settings.ISettingsService>().Current.VirgilTone);
            // Hosted shutdown takes ownership of disposal so Host.Dispose() cannot wait a second time.
            return new HostedLocalAiCoordinator(coordinator);
        });
        services.AddHostedService<LocalAiHostedShutdownService>();
        services.AddSingleton<LocalAiViewModel>();
        services.AddSingleton<LocalAiView>();
        services.AddSingleton<ToneSettingsViewModel>();
        services.AddSingleton<ToneSettingsPanel>();
        services.AddSingleton<LocalAiSettingsPanel>();
        services.AddSingleton<BugReportViewModel>(sp => new BugReportViewModel(sp.GetRequiredService<IProcessRunner>(),
            BugReportContext.From(sp.GetRequiredService<ApplicationVersionService>(), sp.GetRequiredService<IWindowsVersionSource>().Read())));
        services.AddSingleton<BugReportPanel>(sp => new BugReportPanel(sp.GetRequiredService<BugReportViewModel>()));
        services.AddSingleton<HomePrioritiesViewModel>(sp => new HomePrioritiesViewModel(
            sp.GetRequiredService<ISystemStatusStore>(), sp.GetRequiredService<IProcessRunner>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ConnectionStatusViewModel>(sp => new ConnectionStatusViewModel(
            sp.GetRequiredService<IConnectionStatusStore>(), sp.GetRequiredService<TimeProvider>(), new WindowsNetworkChangeSignal()));
        services.AddSingleton<NetworkViewModel>(sp => new NetworkViewModel(sp.GetRequiredService<INetworkStatusReader>()));
        services.AddSingleton<NetworkView>(sp => new NetworkView { DataContext = sp.GetRequiredService<NetworkViewModel>() });
        services.AddSingleton<StartupViewModel>(sp => new StartupViewModel(sp.GetRequiredService<IStartupInventorySource>(), sp.GetRequiredService<StartupChangeService>(), sp.GetRequiredService<IConfirmationService>()));
        services.AddSingleton<StartupView>(sp => new StartupView(sp.GetRequiredService<StartupViewModel>()));
        services.AddSingleton<IVirgilInstallerDownloader>(_ => new GitHubVirgilInstallerDownloader(new System.Net.Http.HttpClient(new System.Net.Http.SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ActivityHeadersPropagator = null }) { Timeout = System.Threading.Timeout.InfiniteTimeSpan }, Path.Combine(Path.GetTempPath(), "Virgil", "updates")));
        services.AddSingleton<IVirgilUpdateDialog>(_ => new VirgilUpdateDialogService());
        services.AddSingleton<VirgilReleaseViewModel>(sp => new VirgilReleaseViewModel(sp.GetRequiredService<VirgilReleaseChecker>(),
            sp.GetRequiredService<ApplicationVersionService>(), sp.GetRequiredService<Virgil.Core.Settings.ISettingsService>(), sp.GetRequiredService<IProcessRunner>(),
            sp.GetRequiredService<IVirgilInstallerDownloader>(), sp.GetRequiredService<IVirgilUpdateDialog>()));
        services.AddSingleton<VirgilReleaseView>(sp => new VirgilReleaseView(sp.GetRequiredService<VirgilReleaseViewModel>()));
        services.AddSingleton<IHardwareSensorProbe>(_ => new WindowsHardwareSensorProbe());
        services.AddSingleton<DiagnosticViewModel>(sp => new DiagnosticViewModel(sp.GetRequiredService<DiagnosticModule>(), sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<IConfirmationService>(), sp.GetRequiredService<ISystemStatusStore>(), sp.GetRequiredService<IHardwareSensorProbe>()));
        services.AddSingleton<DiagnosticView>(sp => new DiagnosticView(sp.GetRequiredService<DiagnosticViewModel>()));
        services.AddSingleton<CleanupViewModel>(sp => new CleanupViewModel(
            sp.GetRequiredService<CleanupMaintenanceModule>(),
            sp.GetRequiredService<IProcessRunner>(),
            sp.GetRequiredService<IReportHistoryService>(), sp.GetRequiredService<IConfirmationService>(),
            sp.GetRequiredService<QuarantineService>(), sp.GetRequiredService<ICleanupEstimateService>(), sp.GetRequiredService<ISystemStatusStore>()));
        services.AddSingleton<CleanupView>(sp => new CleanupView(sp.GetRequiredService<CleanupViewModel>()));
        services.AddSingleton<UpdatesViewModel>(sp => new UpdatesViewModel(
            sp.GetRequiredService<IUpdateScanService>(), sp.GetRequiredService<IUpdateExecutionService>(),
            sp.GetRequiredService<WindowsUpdateStatusService>(), sp.GetRequiredService<IProcessRunner>(),
            sp.GetRequiredService<IReportHistoryService>(), sp.GetRequiredService<IConfirmationService>(),
            sp.GetRequiredService<IUpdateSequenceService>(), sp.GetRequiredService<WingetClientModuleService>()));
        services.AddSingleton<UpdatesView>(sp => new UpdatesView(sp.GetRequiredService<UpdatesViewModel>()));
        services.AddSingleton<InterventionsViewModel>(sp => new InterventionsViewModel(
            sp.GetRequiredService<IInterventionDiagnosticService>(), sp.GetRequiredService<IInterventionExecutionService>(),
            sp.GetRequiredService<InterventionReportBuilder>(), sp.GetRequiredService<IReportHistoryService>(),
            sp.GetRequiredService<IConfirmationService>()));
        services.AddSingleton<InterventionsView>(sp => new InterventionsView(sp.GetRequiredService<InterventionsViewModel>()));
        services.AddSingleton<ResourcesViewModel>(sp => new ResourcesViewModel(
            sp.GetRequiredService<IResourceMonitoringService>(), sp.GetRequiredService<IProcessActionService>(),
            sp.GetRequiredService<ResourceReportBuilder>(), sp.GetRequiredService<IReportHistoryService>(),
            sp.GetRequiredService<IConfirmationService>(),
            new FullShutdownRequester(sp.GetRequiredService<IProcessRunner>(), sp.GetRequiredService<IConfirmedPlanGate>()),
            otherOperationInProgress: () =>
                !sp.GetRequiredService<CleanupViewModel>().IsIdle ||
                !sp.GetRequiredService<UpdatesViewModel>().IsIdle ||
                !sp.GetRequiredService<InterventionsViewModel>().IsIdle ||
                !sp.GetRequiredService<ApplicationsViewModel>().IsIdle ||
                sp.GetRequiredService<DiagnosticViewModel>() is { IsRefreshing: true } or { ExecuteDecisionCommand.IsRunning: true } ||
                sp.GetRequiredService<StartupViewModel>() is { IsRefreshing: true } or { IsChanging: true } ||
                sp.GetRequiredService<LocalAiViewModel>() is { IsDownloading: true } or { IsUninstalling: true } or
                    { SetEnabledCommand.IsRunning: true } or { UpdateModelFolderCommand.IsRunning: true } or
                    { StopEngineCommand.IsRunning: true } or { ShutdownCommand.IsRunning: true } ||
                sp.GetRequiredService<VirgilReleaseViewModel>() is { IsDownloading: true } or { InstallUpdateCommand.IsRunning: true }));
        services.AddSingleton<ResourcesView>(sp => new ResourcesView(sp.GetRequiredService<ResourcesViewModel>()));
        services.AddTransient<IInstallationLocationService>(sp =>
            new Virgil.Infrastructure.Applications.InstallationLocationService(sp.GetRequiredService<IProcessRunner>()));
        services.AddSingleton<IApplicationIconLoader, Virgil.Infrastructure.Applications.ApplicationIconLoader>();
        services.AddSingleton<IApplicationUninstallConfirmationDialog>(_ => new ApplicationUninstallConfirmationDialogService());
        services.AddSingleton<ApplicationsViewModel>(sp => new ApplicationsViewModel(
            sp.GetRequiredService<IApplicationInventoryService>(), sp.GetRequiredService<ApplicationUninstallService>(),
            sp.GetRequiredService<IProcessRunner>(), sp.GetRequiredService<IReportHistoryService>(),
            sp.GetRequiredService<IApplicationUninstallConfirmationDialog>(), sp.GetRequiredService<IConfirmationService>(),
            sp.GetRequiredService<IInstallationLocationService>(), sp.GetRequiredService<IApplicationIconLoader>()));
        services.AddSingleton<ApplicationsView>(sp => new ApplicationsView(sp.GetRequiredService<ApplicationsViewModel>()));
        services.AddSingleton<IFileSaveDialog>(_ => new SaveFileDialogService());
        services.AddSingleton<ReportsHistoryViewModel>(sp => new ReportsHistoryViewModel(
            sp.GetRequiredService<IReportHistoryService>(), sp.GetRequiredService<IReportExportService>(),
            sp.GetRequiredService<IFileSaveDialog>()));
        services.AddSingleton<ReportsHistoryView>(sp => new ReportsHistoryView(sp.GetRequiredService<ReportsHistoryViewModel>()));
        services.AddSingleton<MainWindow>(sp => new MainWindow(sp.GetRequiredService<ISystemScanService>(),
            sp.GetRequiredService<IReportHistoryService>(), sp.GetRequiredService<IReportExportService>(),
            sp.GetRequiredService<CleanupView>(), sp.GetRequiredService<UpdatesView>(), sp.GetRequiredService<InterventionsView>(),
            sp.GetRequiredService<ResourcesView>(), sp.GetRequiredService<ApplicationsView>(), sp.GetRequiredService<ReportsHistoryView>(), sp.GetRequiredService<DiagnosticView>(), sp.GetRequiredService<VirgilReleaseView>(), sp.GetRequiredService<VirgilReleaseViewModel>(), sp.GetRequiredService<BugReportPanel>(), sp.GetRequiredService<StartupView>(), sp.GetRequiredService<NetworkView>(), sp.GetRequiredService<ISystemStatusStore>(),
            sp.GetRequiredService<HomePrioritiesViewModel>(), sp.GetRequiredService<ConnectionStatusViewModel>(), sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<LocalAiView>(), sp.GetRequiredService<LocalAiSettingsPanel>(), sp.GetRequiredService<LocalAiViewModel>()));
        return services;
    }

}
