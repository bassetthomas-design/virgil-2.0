using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Virgil.App.Views;
using Virgil.Contracts.Applications;
using Xunit;

namespace Virgil.Tests;

public sealed class ApplicationsFilterSelectionTests
{
    [Fact]
    public async Task Null_filter_from_the_view_restores_the_previous_filter()
    {
        var fixture = CreateFixture();
        await fixture.Analyze();
        var initialNames = fixture.Cards.Select(card => card.DisplayName).ToArray();
        Assert.Equal(new[] { ApplicationsViewModelTests.Safe().DisplayName }, initialNames);

        var notifications = new List<string>();
        fixture.Vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(fixture.Vm.SelectedFilter))
                notifications.Add(fixture.Vm.SelectedFilter);
        };

        foreach (var expected in new[] { "Applications", "Store", "TOUT" })
        {
            fixture.Vm.SelectedFilter = expected;
            var names = fixture.Cards.Select(card => card.DisplayName).ToArray();
            notifications.Clear();

            fixture.Vm.SelectedFilter = null!;

            Assert.Equal(expected, fixture.Vm.SelectedFilter);
            Assert.Equal(names, fixture.Cards.Select(card => card.DisplayName));
            Assert.NotEmpty(notifications);
            Assert.Equal(expected, notifications[^1]);
        }

        Assert.Empty(fixture.Runner.Requests);
        Assert.Empty(fixture.Dialog.Calls);
    }

    [Fact]
    [Trait("Category", "Windows")]
    public Task Deselecting_the_active_segment_keeps_it_selected() => ThemeContrastTests.OnSta(async () =>
    {
        var fixture = CreateFixture();
        await fixture.Analyze();
        var view = new ApplicationsView(fixture.Vm);
        var window = Show(view);
        try
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var filter = Assert.IsType<ListBox>(view.FindName("ApplicationFilterBox"));

            foreach (var (index, expected) in new[] { (2, "Store"), (0, "Applications") })
            {
                filter.SelectedIndex = index;
                Assert.Equal(expected, fixture.Vm.SelectedFilter);
                Assert.IsType<ListBoxItem>(filter.ItemContainerGenerator.ContainerFromIndex(index)).IsSelected = false;

                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

                Assert.Equal(expected, fixture.Vm.SelectedFilter);
                Assert.Equal(index, filter.SelectedIndex);
                Assert.Equal(expected, Assert.IsType<ListBoxItem>(filter.SelectedItem).Content);
            }

            Assert.Empty(fixture.Runner.Requests);
            Assert.Empty(fixture.Dialog.Calls);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public async Task Filter_values_without_segment_and_search_are_unchanged()
    {
        var fixture = CreateFixture();
        await fixture.Analyze();

        foreach (var value in new[] { "Applications", "Jeux", "Store", "Système", "TOUT" })
        {
            fixture.Vm.SelectedFilter = value;
            Assert.Equal(value, fixture.Vm.SelectedFilter);
            Assert.Equal(fixture.Vm.FilteredApplications().Select(app => app.DisplayName),
                fixture.Cards.Select(card => card.DisplayName));
        }

        fixture.Vm.SearchText = ApplicationsViewModelTests.Safe().DisplayName;
        Assert.Equal(fixture.Vm.SearchText, Assert.Single(fixture.Cards).DisplayName);
        fixture.Vm.SearchText = "Nom absent de l’inventaire";
        Assert.Empty(fixture.Cards);
        Assert.Empty(fixture.Runner.Requests);
        Assert.Empty(fixture.Dialog.Calls);
    }

    private static ApplicationsViewModelTests.Fixture CreateFixture()
    {
        var fixture = new ApplicationsViewModelTests.Fixture();
        var safe = ApplicationsViewModelTests.Safe();
        fixture.Inventory.Report = new()
        {
            Applications = [safe, safe with
            {
                Id = "protected", DisplayName = "Runtime", RiskLevel = ApplicationRiskLevel.Protected,
                CanUninstall = false, IsSystemComponent = true
            }]
        };
        return fixture;
    }

    private static Window Show(FrameworkElement content)
    {
        var window = new Window { Content = content, Width = 1280, Height = 720,
            Background = (Brush)Application.Current.FindResource("App.BackgroundBrush"),
            Foreground = (Brush)Application.Current.FindResource("App.TextPrimaryBrush"),
            FontFamily = new FontFamily("Segoe UI"), ShowInTaskbar = false };
        window.Show();
        content.Measure(new Size(1280, 720));
        content.Arrange(new Rect(0, 0, 1280, 720));
        window.UpdateLayout();
        return window;
    }
}
