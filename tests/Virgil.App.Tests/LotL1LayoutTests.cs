using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using Virgil.App.ViewModels;
using Virgil.App.Views;
using Virgil.Contracts;
using Virgil.Core.Cleanup;
using Xunit;

namespace Virgil.Tests;

public sealed class LotL1LayoutTests
{
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XName Name = XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml");
    private const string AutomationId = "AutomationProperties.AutomationId";
    private const string Vertical = "ScrollViewer.VerticalScrollBarVisibility";
    private const string Card = "{StaticResource VirgilHudCard}";

    [Fact]
    public void Release_banner_is_at_the_top_of_home_and_header_keeps_its_badges()
    {
        var document = ReadXaml("MainWindow.xaml");
        var home = Named(document, "HomeContentGrid");
        var header = Named(document, "HeaderPanel");
        var host = Named(home, "ReleasePanelHost");
        var border = Assert.IsType<XElement>(host.Parent);
        Assert.Equal(Wpf + "Border", border.Name);
        Assert.Equal(Card, Attr(border, "Style"));
        Assert.Null(border.Attribute("Grid.Row"));
        Assert.Null(border.Attribute("Grid.ColumnSpan"));
        Assert.Equal("0,0,0,12", Attr(border, "Margin"));
        Assert.DoesNotContain(header.Descendants(), element => Attr(element, Name) == "ReleasePanelHost");
        foreach (var badge in new[] { "StatusText", "SessionTimeText", "ConnectionBadgesHost" })
            Named(header, badge);
        Assert.DoesNotContain(header.Descendants(Wpf + "Border"), element =>
            Attr(element, "Style") == Card && Attr(element, "Grid.Row") == "1");
        Assert.Same(border, Assert.IsType<XElement>(border.Parent).Elements().First());

        Assert.Matches(@"ReleasePanelHost\.Children\.Add\(releaseView\);\s*ReleasePanelHost\.Children\.Add\(bugReportPanel\);",
            Read("MainWindow.xaml.cs"));
    }

    [Fact]
    public void Home_scrolls_release_scan_and_report_together()
    {
        var home = Named(ReadXaml("MainWindow.xaml"), "HomeContentGrid");
        var page = Assert.Single(home.Descendants(Wpf + "ScrollViewer"));
        Assert.Same(page, Assert.Single(home.Elements()));
        Assert.Equal("HomePageScroll", Attr(page, AutomationId));
        Assert.Equal("Auto", Attr(page, "VerticalScrollBarVisibility"));
        Assert.Equal("Disabled", Attr(page, "HorizontalScrollBarVisibility"));
        Assert.Equal("False", Attr(page, "Focusable"));
        var content = Assert.Single(page.Elements());
        Assert.Collection(content.Elements(),
            release => Named(release, "ReleasePanelHost"),
            scan =>
            {
                Named(scan, "VirgilCore");
                Named(scan, "MainScanButton");
                Named(scan, "ScanProgressPanel");
            },
            report =>
            {
                Assert.Single(report.Descendants(Wpf + "TextBlock"), block => Attr(block, "Text") == "RAPPORT TACTIQUE");
                Named(report, "PrioritiesPanel");
                var security = Named(report, "ConnectionSecurityPanel");
                Assert.Equal("1", Attr(security, "Grid.Column"));
                Assert.Equal("3", Attr(Assert.IsType<XElement>(security.Parent), "Grid.Row"));
            });
        Assert.Empty(page.Descendants(Wpf + "ScrollViewer"));
    }

    [Fact]
    public void Metrics_follow_home_visibility_and_keep_the_four_cards()
    {
        var metrics = Named(ReadXaml("MainWindow.xaml"), "MetricsContainer");
        Assert.Equal("{Binding Visibility, ElementName=HomeContentGrid}", Attr(metrics, "Visibility"));
        Assert.Equal("4", Attr(metrics, "Columns"));
        Assert.Equal(new[] { "MemoryMetricCard", "DiskMetricCard", "CleanupMetricCard", "PriorityMetricCard" },
            metrics.Elements().Where(element => !element.Name.LocalName.Contains('.')).Select(element => Attr(element, Name)));
        Assert.DoesNotMatch(@"MetricsContainer\.Visibility\s*=", Read("MainWindow.xaml.cs"));
    }

    [Fact]
    public void Cleanup_scrolls_below_fixed_actions_and_keeps_overlays_outside()
    {
        var document = ReadXaml("Views/CleanupView.xaml");
        var root = Named(document, "CleanupContentRoot");
        var page = Assert.Single(root.Descendants(Wpf + "ScrollViewer"));
        Assert.Same(root, page.Parent);
        Assert.Equal("CleanupPageScroll", Attr(page, AutomationId));
        Assert.Equal("2", Attr(page, "Grid.Row"));
        Assert.Equal("Auto", Attr(page, "VerticalScrollBarVisibility"));
        Assert.Equal("Disabled", Attr(page, "HorizontalScrollBarVisibility"));
        foreach (var button in new[] { "AnalyzeZonesButton", "AnalyzeAgainButton", "LaunchCleanupButton" })
            Assert.DoesNotContain(page, Named(root, button).Ancestors());

        var zones = Named(page, "ZonesPanel");
        Assert.Null(zones.Attribute("MaxHeight"));
        Assert.Equal("Disabled", Attr(zones, Vertical));
        Assert.Equal("False", Attr(zones, "ScrollViewer.CanContentScroll"));
        Assert.Equal("False", Attr(zones, "VirtualizingPanel.IsVirtualizing"));

        // Exceptions E2 : aucune borne à 500 sur les zones logicielles ni sur le manifeste historique.
        var rows = BoundList(page, "Rows");
        var quarantine = BoundList(page, "QuarantineItems");
        AssertVirtualized(rows, "420");
        AssertVirtualized(quarantine, "240");
        Assert.All(page.Descendants(Wpf + "ListBox").Except([rows, quarantine]),
            list => Assert.Equal("Disabled", Attr(list, Vertical)));

        var overlays = document.Descendants().Where(element =>
            (int?)element.Attribute("Panel.ZIndex") >= 20 || Attr(element, Name)?.EndsWith("Overlay", StringComparison.Ordinal) == true);
        Assert.All(overlays, overlay => Assert.DoesNotContain(page, overlay.Ancestors()));
    }

    [Fact]
    public void Technical_repair_details_grow_inside_the_page()
    {
        var document = ReadXaml("Views/InterventionsView.xaml");
        var details = Named(document, "InterventionsTechnicalDetails");
        var text = Assert.Single(details.Descendants(Wpf + "TextBox"));
        Assert.Equal(Wpf + "Expander", details.Name);
        Assert.Null(text.Attribute("MaxHeight"));
        Assert.Equal("Disabled", Attr(text, "VerticalScrollBarVisibility"));
        var page = Assert.Single(details.Ancestors(Wpf + "ScrollViewer"));
        Assert.Empty(page.Descendants(Wpf + "ScrollViewer"));
    }

    [Theory]
    [Trait("Category", "Windows")]
    [InlineData("disabled list", true)]
    [InlineData("active list", false)]
    [InlineData("read-only text", true)]
    [InlineData("list at bottom", true)]
    [InlineData("nested active list", false)]
    [InlineData("nested list at bottom", true)]
    public Task Wheel_reaches_the_page_only_when_the_control_cannot_scroll(string scenario, bool movePage) =>
        ThemeContrastTests.OnSta(async () =>
        {
            // Le premier commit doit compiler avant l'ajout de l'utilitaire.
            var type = Type.GetType("Virgil.App.Controls.ScrollWheelForwarding, Virgil.App");
            Assert.NotNull(type);
            var register = type.GetMethod("Register");
            Assert.NotNull(register);
            register.Invoke(null, null);
            register.Invoke(null, null);

            var list = new ListBox { Height = 120, ItemsSource = Enumerable.Range(1, 100) };
            ScrollViewer.SetVerticalScrollBarVisibility(list, scenario == "disabled list"
                ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
            Control control = scenario == "read-only text"
                ? new TextBox { IsReadOnly = true, Text = string.Join("\n", Enumerable.Range(1, 100)),
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled }
                : list;
            var atBottom = scenario.EndsWith("at bottom", StringComparison.Ordinal);
            UIElement pageChild = control;
            if (scenario.StartsWith("nested ", StringComparison.Ordinal))
            {
                var outer = new ListBox { Items = { list } };
                ScrollViewer.SetVerticalScrollBarVisibility(outer, ScrollBarVisibility.Disabled);
                pageChild = outer;
            }

            var page = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = new StackPanel { Children = { pageChild, new Border { Height = 1200 } } }
            };
            var window = Show(page);
            try
            {
                await Settle(window);
                var inner = Assert.Single(VisualDescendants<ScrollViewer>(control));
                if (!movePage || atBottom)
                    Assert.True(inner.ScrollableHeight > 0);
                if (atBottom)
                {
                    inner.ScrollToBottom();
                    await Settle(window);
                    Assert.Equal(inner.ScrollableHeight, inner.VerticalOffset);
                }

                var preview = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120)
                {
                    RoutedEvent = UIElement.PreviewMouseWheelEvent
                };
                control.RaiseEvent(preview);
                Assert.Equal(movePage, preview.Handled);
                if (!preview.Handled)
                {
                    var item = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(0));
                    item.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120)
                    {
                        RoutedEvent = UIElement.MouseWheelEvent
                    });
                }

                await Settle(window);
                Assert.Equal(movePage, page.VerticalOffset > 0);
                if (!movePage)
                    Assert.True(inner.VerticalOffset > 0);
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    [Trait("Category", "Windows")]
    public Task Cleanup_at_1024_by_557_has_a_scrollable_page_and_only_expected_internal_scrollbars() =>
        ThemeContrastTests.OnSta(async () =>
        {
            var fixture = new CleanupViewModelTests.Fixture();
            var ports = new CleanupLotAReproductionTests.CapturePorts();
            var scanner = new AdditionalCleanupScanner(ports, ports, ports, new LeftoverAnalyzer(),
                new PersonalFolderPolicy(ports), TimeProvider.System);
            var preview = CleanupSelectionTests.Preview(CleanupClassification.Cleanable);
            fixture.Previews.Handler = async token => (await scanner.ScanAsync(token)).Concat(
                Enumerable.Range(1, 12).Select(index => preview with
                {
                    Definition = preview.Definition with { DisplayName = $"Temp {index}", RootPath = Path.GetFullPath($"temp-{index}") }
                })).ToArray();
            await fixture.Analyze();
            fixture.Vm.QuarantineItems.Add(new QuarantineItemViewModel(
                new QuarantineEntry(Guid.NewGuid(), "zone/old.tmp", preview.Definition, 4,
                    new string('A', 64), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(7)), DateTimeOffset.UtcNow));

            var view = new CleanupView(fixture.Vm);
            var window = Show(view);
            try
            {
                await Settle(window);
                var category = VisualDescendants<Expander>(view).First(expander =>
                    expander.DataContext is CleanupCategoryItem item && item.Rows.Count > 1 && Equals(expander.Header, item.Header));
                category.IsExpanded = true;
                var quarantine = Assert.Single(VisualDescendants<Expander>(view), expander => Equals(expander.Header, "Quarantaine"));
                quarantine.IsExpanded = true;
                await Settle(window);

                var page = Assert.Single(VisualDescendants<ScrollViewer>(view), scroll =>
                    AutomationProperties.GetAutomationId(scroll) == "CleanupPageScroll");
                Assert.True(page.ScrollableHeight > 0);
                Assert.True(page.IsVisible);
                Assert.Equal(Visibility.Visible, page.ComputedVerticalScrollBarVisibility);
                var zones = Assert.IsType<ListBox>(view.FindName("ZonesPanel"));
                Assert.Equal(Visibility.Collapsed, Assert.Single(VisualDescendants<ScrollViewer>(zones),
                    scroll => ReferenceEquals(scroll.TemplatedParent, zones)).ComputedVerticalScrollBarVisibility);
                var rows = Assert.Single(VisualDescendants<ListBox>(category));
                var rowsScroll = Assert.Single(VisualDescendants<ScrollViewer>(rows),
                    scroll => ReferenceEquals(scroll.TemplatedParent, rows));
                var quarantineList = Assert.Single(VisualDescendants<ListBox>(quarantine));
                var quarantineScroll = Assert.Single(VisualDescendants<ScrollViewer>(quarantineList),
                    scroll => ReferenceEquals(scroll.TemplatedParent, quarantineList));
                Assert.Equal(Visibility.Collapsed, quarantineScroll.ComputedVerticalScrollBarVisibility);
                var allowed = new[] { page, rowsScroll };
                var visible = VisualDescendants<ScrollViewer>(view).Where(scroll =>
                    scroll.IsVisible && scroll.ComputedVerticalScrollBarVisibility == Visibility.Visible);
                Assert.All(visible, scroll => Assert.Contains(scroll, allowed));
            }
            finally
            {
                window.Close();
            }
        });

    private static void AssertVirtualized(XElement list, string maxHeight)
    {
        Assert.Equal(maxHeight, Attr(list, "MaxHeight"));
        Assert.Equal("True", Attr(list, "VirtualizingPanel.IsVirtualizing"));
        Assert.Equal("True", Attr(list, "ScrollViewer.CanContentScroll"));
        Assert.Equal("Auto", Attr(list, Vertical));
    }

    private static XElement BoundList(XContainer root, string source) =>
        Assert.Single(root.Descendants(Wpf + "ListBox"), element => Attr(element, "ItemsSource") == $"{{Binding {source}}}");

    private static XElement Named(XContainer root, string name) =>
        Assert.Single(root.Descendants(), element => Attr(element, Name) == name);

    private static string? Attr(XElement element, XName name) => (string?)element.Attribute(name);
    private static XDocument ReadXaml(string path) => XDocument.Parse(Read(path));
    private static string Read(string path) => File.ReadAllText(Path.Combine(TestRepositoryRoot.FindRepositoryRoot(),
        "src", "Virgil.App", path)).ReplaceLineEndings("\n");

    private static Window Show(FrameworkElement view)
    {
        var window = new Window
        {
            Content = view, Width = 1024, Height = 557, ShowInTaskbar = false,
            Background = Brushes.White, Foreground = Brushes.Black
        };
        window.Show();
        window.UpdateLayout();
        return window;
    }

    private static async Task Settle(Window window)
    {
        window.UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
    }

    private static IEnumerable<T> VisualDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var descendant in VisualDescendants<T>(child)) yield return descendant;
        }
    }
}
