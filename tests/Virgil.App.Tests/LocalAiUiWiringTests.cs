using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Virgil.App.Hosting;
using Virgil.App.ViewModels;
using Virgil.App.Views;
using Virgil.Core.LocalAi;
using Virgil.Infrastructure.Storage;
using Xunit;
using static Virgil.Tests.TestRepositoryRoot;

namespace Virgil.Tests;

public sealed class LocalAiUiWiringTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly TimeSpan TestDeadline = TimeSpan.FromSeconds(8);

    [Fact]
    public void Navigation_is_disabled_by_default_with_a_visible_tooltip()
    {
        var navigation = Load("MainWindow.xaml").Descendants().Single(element =>
            (string?)element.Attribute(Xaml + "Name") == "NavigationPanel");
        var button = Assert.Single(navigation.Elements(), element =>
            (string?)element.Attribute(Xaml + "Name") == "LocalAiNavButton");

        Assert.Equal("False", (string?)button.Attribute("IsEnabled"));
        Assert.Equal("True", (string?)button.Attribute("ToolTipService.ShowOnDisabled"));
        Assert.Equal("Configurez et activez le module IA local dans « Réglages IA » pour parler à Virgil.",
            (string?)button.Attribute("ToolTip"));
        Assert.Equal("Parler à Virgil", (string?)button.Attribute("AutomationProperties.Name"));
        var settings = Assert.IsType<XElement>(button.NextNode);
        Assert.Equal("LocalAiSettingsNavButton", (string?)settings.Attribute(Xaml + "Name"));
        Assert.Null(settings.Attribute("IsEnabled"));
        Assert.Equal("Réglages IA", (string?)settings.Attribute("AutomationProperties.Name"));
        Assert.Equal("LocalAiSettings_Click", (string?)settings.Attribute("Click"));
        Assert.Equal("ReportsNavButton", (string?)Assert.IsType<XElement>(button.PreviousNode).Attribute(Xaml + "Name"));
    }

    [Fact]
    public void Chat_limits_the_question_and_exposes_only_chat_commands()
    {
        var view = Load("Views/LocalAiView.xaml");
        var input = Assert.Single(view.Descendants(), element => element.Name.LocalName == "TextBox");
        Assert.Equal("1000", (string?)input.Attribute("MaxLength"));
        Assert.Equal("True", (string?)input.Attribute("AcceptsReturn"));
        Assert.Equal("QuestionInput_PreviewKeyDown", (string?)input.Attribute("PreviewKeyDown"));
        Assert.Equal("{Binding QuestionText, UpdateSourceTrigger=PropertyChanged}", (string?)input.Attribute("Text"));
        var messages = Assert.Single(view.Descendants(), element => element.Name.LocalName == "ItemsControl");
        Assert.Equal("{Binding Messages}", (string?)messages.Attribute("ItemsSource"));
        Assert.Equal("ScrollViewer", messages.Parent?.Name.LocalName);
        Assert.Equal(["{Binding NewConversationCommand}", "{Binding StopEngineCommand}", "{Binding CopyLastReplyCommand}",
                "{Binding CancelQuestionCommand}", "{Binding SendQuestionCommand}"],
            view.Descendants().Attributes("Command").Select(attribute => attribute.Value));
        var labels = view.Descendants().Attributes("Content").Select(attribute => attribute.Value).ToArray();
        Assert.Contains("Nouvelle conversation", labels);
        Assert.Contains("Copier la réponse", labels);
        Assert.Contains("Aller à l’accueil", labels);
        Assert.Contains("Arrêter le moteur IA", labels);
        Assert.Contains("{Binding EngineStateText}", view.Descendants().Attributes("Text").Select(a => a.Value));
        Assert.Contains("_localAiView.ReturnHomeRequested += (_, _) => ShowHome();",
            File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src", "Virgil.App", "MainWindow.xaml.cs")),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Hosted_coordinator_forwards_engine_state_changes()
    {
        var source = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src", "Virgil.App", "Hosting",
            "LocalAiHostedShutdownService.cs"));
        Assert.Contains("public bool IsServerRunning => inner.IsServerRunning;", source, StringComparison.Ordinal);
        Assert.Contains("add => inner.ServerStateChanged += value;", source, StringComparison.Ordinal);
        Assert.Contains("remove => inner.ServerStateChanged -= value;", source, StringComparison.Ordinal);
        Assert.Contains("UninstallAsync(CancellationToken ct) => inner.UninstallAsync(ct);", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Settings_display_explicit_consent_and_installation_controls()
    {
        var panel = Load("Views/LocalAiSettingsPanel.xaml");
        var presentation = panel.Name.Namespace;
        Assert.Contains(panel.Descendants(), element => element.Name.LocalName == "CheckBox" &&
            (string?)element.Attribute("IsChecked") == "{Binding HasDownloadConsent, Mode=TwoWay}");
        var scroll = Assert.Single(panel.Descendants(), e => e.Name.LocalName == "ScrollViewer");
        Assert.Equal("Auto", (string?)scroll.Attribute("VerticalScrollBarVisibility"));
        Assert.Equal(["1. Choisir le dossier ou la clé USB", "2. Autoriser le téléchargement",
            "3. Télécharger et vérifier", "4. Activer l’assistant local"],
            scroll.Descendants().Attributes("Text").Select(a => a.Value).Where(t => char.IsDigit(t[0])));
        Assert.Equal(["{Binding OpenFolderCommand}", "{Binding InstallCommand}", "{Binding CancelDownloadCommand}",
            "{Binding RequestUninstallCommand}", "{Binding ConfirmUninstallCommand}", "{Binding CancelUninstallCommand}"],
            panel.Descendants().Attributes("Command").Select(attribute => attribute.Value));
        Assert.Contains(panel.Descendants(presentation + "Button"), button => (string?)button.Attribute("Content") == "Supprimer le module IA"
            && (string?)button.Attribute("Command") == "{Binding RequestUninstallCommand}");
        var confirmation = Assert.Single(panel.Descendants(presentation + "Border"), e => (string?)e.Attribute("Visibility") ==
            "{Binding IsUninstallConfirmationVisible, Converter={StaticResource BoolToVisibility}}");
        Assert.Equal(["Confirmer la suppression", "Annuler"], confirmation.Descendants(presentation + "Button")
            .Attributes("Content").Select(a => a.Value));
        Assert.Equal(["{Binding ConfirmUninstallCommand}", "{Binding CancelUninstallCommand}"],
            confirmation.Descendants(presentation + "Button").Attributes("Command").Select(a => a.Value));
        Assert.Contains(panel.Descendants(), element => element.Name.LocalName == "ProgressBar" &&
            (string?)element.Attribute("Value") == "{Binding DownloadPercent, Mode=OneWay}");
    }

    [Fact]
    public async Task Hosted_start_is_idle_and_stop_calls_the_coordinator()
    {
        var coordinator = new StubCoordinator(_ => Task.CompletedTask);
        var hosted = new LocalAiHostedShutdownService(coordinator);

        await hosted.StartAsync(default);
        Assert.False(coordinator.StopToken.Task.IsCompleted);

        await hosted.StopAsync(default).WaitAsync(TestDeadline);
        var token = await coordinator.StopToken.Task.WaitAsync(TestDeadline);
        Assert.True(token.CanBeCanceled);
    }

    [Fact]
    public async Task Hosted_stop_returns_at_its_deadline_even_if_the_coordinator_ignores_cancellation()
    {
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = new StubCoordinator(_ => blocked.Task);
        var hosted = new LocalAiHostedShutdownService(coordinator);

        try
        {
            var stopping = hosted.StopAsync(default);
            var token = await coordinator.StopToken.Task.WaitAsync(TestDeadline);
            Assert.False(token.IsCancellationRequested);
            await stopping.WaitAsync(TestDeadline);
            Assert.True(token.IsCancellationRequested);
            Assert.False(blocked.Task.IsCompleted);
        }
        finally
        {
            blocked.TrySetResult();
        }
    }

    [Fact]
    public async Task Hosted_stop_ignores_cancellation_and_disposal()
    {
        var coordinator = new StubCoordinator(token => Task.Delay(Timeout.InfiniteTimeSpan, token));
        using var hostCancellation = new CancellationTokenSource();
        var stopping = new LocalAiHostedShutdownService(coordinator).StopAsync(hostCancellation.Token);
        var token = await coordinator.StopToken.Task.WaitAsync(TestDeadline);
        hostCancellation.Cancel();
        await stopping.WaitAsync(TestDeadline);
        Assert.True(token.IsCancellationRequested);

        var disposed = new StubCoordinator(_ => throw new ObjectDisposedException(nameof(ILocalAiCoordinator)));
        await new LocalAiHostedShutdownService(disposed).StopAsync(default).WaitAsync(TestDeadline);
    }

    [Fact]
    [Trait("Category", "Windows")]
    public Task Local_services_and_views_resolve_without_installing_or_starting_the_runtime() => ThemeContrastTests.OnSta(async () =>
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var services = new ServiceCollection().AddVirgilServices().AddVirgilViews();
        services.AddSingleton(new VirgilPaths(root, root));
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });

        var coordinator = provider.GetRequiredService<ILocalAiCoordinator>();
        var model = provider.GetRequiredService<LocalAiViewModel>();
        var hosted = Assert.IsType<LocalAiHostedShutdownService>(provider.GetRequiredService<IHostedService>());
        Assert.Same(model, provider.GetRequiredService<LocalAiView>().DataContext);
        Assert.Same(model, provider.GetRequiredService<LocalAiSettingsPanel>().DataContext);
        await hosted.StartAsync(default);
        var snapshot = coordinator.GetSnapshot();
        Assert.False(model.CanTalkToVirgil);
        Assert.False(model.HasDownloadConsent);
        Assert.False(snapshot.IsServerRunning);
        Assert.False(snapshot.IsRuntimeInstalled);
        Assert.False(snapshot.IsModelInstalled);
        Assert.False(Directory.Exists(root));
        await hosted.StopAsync(default);
    });

    private static XElement Load(string path) =>
        XDocument.Load(Path.Combine(FindRepositoryRoot(), "src", "Virgil.App", path)).Root!;

    private sealed class StubCoordinator(Func<CancellationToken, Task> stop) : ILocalAiCoordinator
    {
        public bool IsServerRunning => false;
        public event EventHandler? ServerStateChanged { add { } remove { } }
        public TaskCompletionSource<CancellationToken> StopToken { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task StopServerAsync(CancellationToken ct)
        {
            StopToken.SetResult(ct);
            return stop(ct);
        }

        public LocalAiStateSnapshot GetSnapshot() => throw new InvalidOperationException();
        public Task<LocalAiStateSnapshot> SetEnabledAsync(bool enabled, CancellationToken ct) => throw new InvalidOperationException();
        public Task<LocalAiStateSnapshot> SetModelFolderAsync(string? folder, CancellationToken ct) => throw new InvalidOperationException();
        public Task<LocalAiDownloadResult> InstallAsync(bool explicitDownloadConsent, IProgress<LocalAiDownloadProgress>? progress, CancellationToken ct) =>
            throw new InvalidOperationException();
        public Task<LocalAiAssistantReply> AskAsync(string question, CancellationToken ct) => throw new InvalidOperationException();
        public Task<LocalAiUninstallResult> UninstallAsync(CancellationToken ct) => throw new InvalidOperationException();
        public void ClearConversation() => throw new InvalidOperationException();
        public Task<LocalAiReportAvailability> GetReportAvailabilityAsync(CancellationToken ct) =>
            throw new InvalidOperationException();
        public ValueTask DisposeAsync() => throw new InvalidOperationException();
    }
}
