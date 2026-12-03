using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Virgil.App.ViewModels;
using Virgil.App.Views;
using Virgil.Contracts;
using Virgil.Core.Cleanup;
using Xunit;

namespace Virgil.Tests;

public sealed class LotN2CleanupTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "Windows")]
    public Task Can_analyze_again_after_success_or_returning_home(bool returnHome) => ThemeContrastTests.OnSta(async () =>
    {
        var fixture = new CleanupViewModelTests.Fixture();
        var vm = fixture.Vm;
        await fixture.Analyze();
        Assert.True(vm.HasCompletedAnalysis);
        Assert.False(vm.IsAnalyzeVisible);
        Assert.True(vm.IsAnalyzeEnabled);
        Assert.True(vm.AnalyzeZonesCommand.CanExecute(null));

        var view = new CleanupView(vm);
        var window = new Window { Content = view, Width = 1200, Height = 820, ShowInTaskbar = false };
        window.Show();
        try
        {
            if (returnHome)
            {
                var homeRequests = 0;
                vm.ReturnHomeRequested += (_, _) =>
                {
                    homeRequests++;
                    window.Content = null;
                };
                vm.ReturnHomeCommand.Execute(null);
                Assert.Equal(1, homeRequests);
                Assert.Null(window.Content);
                window.Content = view;
                Assert.Same(vm, view.DataContext);
                Assert.True(vm.HasCompletedAnalysis);
            }

            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var analyze = Assert.IsType<Button>(view.FindName("AnalyzeZonesButton"));
            var launch = Assert.IsType<Button>(view.FindName("LaunchCleanupButton"));
            var again = Assert.IsType<Button>(view.FindName("AnalyzeAgainButton"));
            Assert.False(analyze.IsVisible);
            Assert.True(launch.IsVisible);
            Assert.True(again.IsVisible);
            Assert.True(again.IsEnabled);
            Assert.Equal("ANALYSER À NOUVEAU", again.Content);
            Assert.Equal("Analyser à nouveau", AutomationProperties.GetName(again));
            var primaryStyle = view.FindResource("VirgilPrimaryButton");
            Assert.Same(primaryStyle, launch.Style);
            Assert.Same(view.FindResource("VirgilSecondaryButton"), again.Style);
            var bar = Assert.IsType<WrapPanel>(launch.Parent);
            Assert.Same(launch, Assert.Single(bar.Children.OfType<Button>(),
                button => button.IsVisible && ReferenceEquals(button.Style, primaryStyle)));

            var command = Assert.IsAssignableFrom<IAsyncRelayCommand>(again.Command);
            Assert.Same(vm.AnalyzeZonesCommand, command);
            fixture.Previews.Items = [];
            await command.ExecuteAsync(null);
            Assert.Empty(vm.Categories);
            Assert.True(vm.HasCompletedAnalysis);
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData("Nettoyage terminé.")]
    [InlineData("Nettoyage terminé avec erreurs.")]
    [InlineData("Nettoyage interrompu.")]
    public async Task Cleanup_execution_requires_a_new_analysis(string status)
    {
        var fixture = new CleanupViewModelTests.Fixture();
        var executionStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (status == "Nettoyage terminé avec erreurs.")
            fixture.Actions.Handler = (_, _) => throw new InvalidOperationException();
        else if (status == "Nettoyage interrompu.")
            fixture.Actions.Handler = async (_, token) =>
            {
                executionStarted.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                throw new InvalidOperationException("Le délai infini doit être annulé.");
            };

        await fixture.Analyze();
        Assert.True(fixture.Vm.HasCompletedAnalysis);
        var pending = fixture.Run();
        try
        {
            Assert.True(fixture.Vm.IsValidationOpen);
            fixture.Vm.ExecuteDecisionCommand.Execute(null);
            if (status == "Nettoyage interrompu.")
            {
                await executionStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
                fixture.Vm.CancelActiveOperation();
            }
        }
        finally
        {
            if (fixture.Vm.IsValidationOpen)
                fixture.Vm.CancelDecisionCommand.Execute(null);
            if (status == "Nettoyage interrompu." && !pending.IsCompleted)
                fixture.Vm.CancelActiveOperation();
            await pending;
        }

        Assert.StartsWith(status + "\n", fixture.Vm.StatusText.ReplaceLineEndings("\n"));
        Assert.StartsWith("Execute:", Assert.Single(fixture.Actions.Order));
        AssertPrimaryAnalysisAvailable(fixture.Vm);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Validation_cancelled_or_refused_preserves_the_analysis(bool refuse)
    {
        var fixture = new CleanupViewModelTests.Fixture();
        fixture.Confirmation.Refuse = refuse;
        await fixture.Analyze();
        var pending = fixture.Run();
        try
        {
            Assert.True(fixture.Vm.IsValidationOpen);
            if (refuse)
                fixture.Vm.ExecuteDecisionCommand.Execute(null);
            else
                fixture.Vm.CancelDecisionCommand.Execute(null);
        }
        finally
        {
            if (fixture.Vm.IsValidationOpen)
                fixture.Vm.CancelDecisionCommand.Execute(null);
            await pending;
        }

        Assert.StartsWith("Cancel:", Assert.Single(fixture.Actions.Order));
        fixture.Vm.CloseReportCommand.Execute(null);
        Assert.True(fixture.Vm.HasCompletedAnalysis);
        Assert.False(fixture.Vm.IsAnalyzeVisible);
        Assert.True(fixture.Vm.IsLaunchCleanupEnabled);
        Assert.True(fixture.Vm.IsAnalyzeEnabled);
        Assert.True(fixture.Vm.AnalyzeZonesCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(false, "Analyse annulée.")]
    [InlineData(true, "Analyse nettoyage indisponible.")]
    public async Task Unsuccessful_reanalysis_restores_primary_analysis(bool error, string status)
    {
        var fixture = new CleanupViewModelTests.Fixture();
        await fixture.Analyze();
        Assert.True(fixture.Vm.HasCompletedAnalysis);

        var gate = new TaskCompletionSource<IReadOnlyList<CleanupZonePreview>>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Previews.Handler = token => gate.Task.WaitAsync(token);
        var pending = fixture.Analyze();
        try
        {
            Assert.False(fixture.Vm.IsAnalyzeEnabled);
            if (error)
                gate.SetException(new InvalidOperationException());
            else
                Assert.True(fixture.Vm.TryCloseOverlay());
        }
        finally
        {
            if (!gate.Task.IsCompleted && !pending.IsCompleted)
                fixture.Vm.CancelActiveOperation();
            await pending;
        }

        Assert.Equal(status, fixture.Vm.StatusText);
        AssertPrimaryAnalysisAvailable(fixture.Vm);
    }

    [Fact]
    public async Task Expiration_refuses_validation_and_allows_a_fresh_analysis()
    {
        var fixture = new CleanupViewModelTests.Fixture();
        var fresh = Assert.Single(fixture.Previews.Items);
        fixture.Previews.Items =
        [
            fresh with { GeneratedAt = DateTimeOffset.UtcNow - CleanupExecutionService.PreviewValidity - TimeSpan.FromMinutes(1) }
        ];
        await fixture.Analyze();
        Assert.True(fixture.Vm.HasCompletedAnalysis);

        var validationOpened = false;
        fixture.Vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(CleanupViewModel.IsValidationOpen) && fixture.Vm.IsValidationOpen)
                validationOpened = true;
        };
        var pending = fixture.Run();
        try
        {
            Assert.False(fixture.Vm.IsValidationOpen);
        }
        finally
        {
            if (fixture.Vm.IsValidationOpen)
                fixture.Vm.CancelDecisionCommand.Execute(null);
            await pending;
        }

        Assert.False(validationOpened);
        Assert.Empty(fixture.Actions.Order);
        Assert.Equal(0, fixture.Confirmation.Calls);
        Assert.Equal("Analyse expirée : relancez l'analyse avant de nettoyer.", fixture.Vm.StatusText);
        AssertPrimaryAnalysisAvailable(fixture.Vm);

        fixture.Previews.Items = [fresh with { GeneratedAt = DateTimeOffset.UtcNow }];
        await fixture.Vm.AnalyzeZonesCommand.ExecuteAsync(null);
        Assert.True(fixture.Vm.HasCompletedAnalysis);
        Assert.False(fixture.Vm.IsAnalyzeVisible);
        Assert.Equal("Prévisualisation disponible. Validation par zone requise.", fixture.Vm.StatusText);
    }

    private static void AssertPrimaryAnalysisAvailable(CleanupViewModel vm)
    {
        Assert.False(vm.HasCompletedAnalysis);
        Assert.True(vm.IsAnalyzeVisible);
        Assert.True(vm.IsAnalyzeEnabled);
        Assert.True(vm.AnalyzeZonesCommand.CanExecute(null));
    }
}
