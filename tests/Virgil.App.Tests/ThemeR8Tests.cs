using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using Virgil.App.ViewModels;
using Virgil.App.Views;
using Virgil.Contracts;
using Virgil.Contracts.Actions;
using Virgil.Core.Actions;
using Virgil.Core.Reports;
using Virgil.Core.Resources;
using Xunit;
using Xunit.Abstractions;

namespace Virgil.Tests;

public sealed class ThemeR8Tests(ITestOutputHelper output)
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const string Card = "{StaticResource VirgilHudCard}";
    private const string Subtitle = "{StaticResource VirgilSubtitle}";
    private const string Scrim = "{DynamicResource App.OverlayScrimBrush}";

    [Fact]
    public void Resources_header_keeps_page_actions_and_context_buttons_live_in_their_cards()
    {
        var root = Load();
        var header = Named(root, "AnalyzeResourcesButton").Parent!;
        Assert.Equal("WrapPanel", header.Name.LocalName);
        Assert.Equal(new[] { "AnalyzeResourcesButton", "HeavyProcessesButton", "ViewResourcesReportButton" },
            header.Elements().Select(node => (string?)node.Attribute(Xaml + "Name")));

        var memory = Named(root, "MemorySummaryText");
        var memoryButton = Named(root, "ReleaseInactiveMemoryButton");
        Assert.Same(memoryButton, Assert.Single(memory.ElementsAfterSelf()));
        Assert.Equal("StackPanel", memory.Parent!.Name.LocalName);
        Assert.Equal("Border", memory.Parent.Parent!.Name.LocalName);
        Assert.Equal(Card, (string?)memory.Parent.Parent.Attribute("Style"));
        Assert.Equal("0,8,0,0", (string?)memoryButton.Attribute("Margin"));
        Assert.Equal("Left", (string?)memoryButton.Attribute("HorizontalAlignment"));

        var session = Named(root, "SessionSummaryText");
        var restart = Named(root, "RestartExplorerButton");
        Assert.Same(restart, session.ElementsAfterSelf().First());
        Assert.Same(With(root, "Text", "GARDE-FOUS", session.Parent), restart.ElementsAfterSelf().First());
        Assert.Equal("StackPanel", session.Parent!.Name.LocalName);
        Assert.Equal("Border", session.Parent.Parent!.Name.LocalName);
        Assert.Equal(Card, (string?)session.Parent.Parent.Attribute("Style"));
        Assert.Equal("0,0,0,10", (string?)restart.Attribute("Margin"));
        Assert.Equal("Left", (string?)restart.Attribute("HorizontalAlignment"));

        Assert.Equal(14, Nodes(root, "Button").Count());
        Assert.DoesNotContain(root.DescendantsAndSelf().Attributes(), attribute =>
            attribute.Value.Contains("ReturnHome", StringComparison.OrdinalIgnoreCase) ||
            attribute.Value.Contains("retour", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(root.Descendants(), node => node.Name.LocalName is "Expander" or "ComboBox" or "TabControl");
    }

    [Fact]
    public void Resources_use_theme_scale_and_scrims()
    {
        var root = Load();
        var violations = root.DescendantsAndSelf().Attributes().Where(attribute =>
            (attribute.Name.LocalName is "FontSize" or "FontWeight" or "FontStyle" or "FontFamily") ||
            ((attribute.Name.LocalName is "Background" or "Foreground" or "BorderBrush" or "Fill" or "Stroke") &&
             !attribute.Value.StartsWith('{')));
        var messages = violations.Select(attribute => $"{attribute.Parent!.Name.LocalName}.{attribute.Name} = {attribute.Value}").ToArray();
        Assert.True(messages.Length == 0, string.Join(Environment.NewLine, messages));

        Assert.Equal("{StaticResource VirgilPageTitle}", (string?)With(root, "Text", "RESSOURCES SYSTÈME").Attribute("Style"));
        Assert.Equal(Subtitle, (string?)With(root, "Text", "RAPPORT RESSOURCES").Attribute("Style"));
        Attributes(Named(root, "ValidationTitleText"),
            """x:Name="ValidationTitleText" Text="{Binding ValidationTitle}" Style="{StaticResource VirgilSubtitle}" TextWrapping="Wrap" """);
        Attributes(With(Named(root, "ProcessesPanel"), "Text", "{Binding Header}"),
            """Text="{Binding Header}" Style="{StaticResource VirgilBodyStrong}" TextWrapping="Wrap" Margin="0,3,0,0" """);
        foreach (var name in new[] { "ResourceValidationOverlay", "ResourcesReportOverlay" })
        {
            var overlay = Named(root, name);
            Assert.Equal("Grid", overlay.Name.LocalName);
            Assert.Equal(Scrim, (string?)overlay.Attribute("Background"));
        }

        AssertValues("""
            AnalyzeResourcesButton
            CloseResourcesReportButton
            CpuSummaryText
            ExecuteResourceActionButton
            HeavyProcessesButton
            MemorySummaryText
            ProcessListHeading
            ProcessSummaryText
            ProcessesPanel
            RecommendationsText
            ReleaseInactiveMemoryButton
            ResourceValidationOverlay
            ResourcesMiniCore
            ResourcesReportOverlay
            ResourcesReportText
            ResourcesScrollViewer
            ResourcesStatusText
            RestartExplorerButton
            SessionSummaryText
            ShutdownComputerButton
            ValidationCore
            ValidationDetailsText
            ValidationSafetyText
            ValidationTitleText
            ViewResourcesReportButton
            """, root.DescendantsAndSelf().Attributes(Xaml + "Name").Select(attribute => attribute.Value));
        AssertValues("""
            ACTION
            ANALYSER RESSOURCES
            ANNULER TOUT
            Afficher les processus lourds
            Analyser les ressources
            Annuler l action ressources
            Aucune fermeture automatique. Processus critiques bloqués. Aucun redémarrage forcé.
            CPU - OBSERVATION COURTE
            Exécuter l action ressources
            FERMER
            FERMER PROPREMENT
            FORCER FERMETURE
            Fermer le rapport ressources
            GARDE-FOUS
            IGNORER
            Qu'est-ce que la mémoire inactive ?
            Mini noyau Virgil ressources
            Mini noyau validation ressources
            OUVRIR EMPLACEMENT
            PASSER
            PROCESSUS LOURDS
            PROCESSUS PRINCIPAUX
            Passer cette action
            RAM
            RAPPORT RESSOURCES
            RECOMMANDATIONS
            RELANCER EXPLORER
            RESSOURCES SYSTÈME
            Relancer Explorer Windows
            SESSION WINDOWS
            VIRGIL
            VOIR LE RAPPORT
            Voir le rapport ressources
            ÉTEINDRE LE PC
            Éteindre complètement le PC
            """, root.DescendantsAndSelf().Attributes()
                .Where(attribute => attribute.Name.LocalName is "Content" or "Header" or "Text" or "Title" or "ToolTip" or "AutomationProperties.Name")
                .Select(attribute => attribute.Value).Where(value => !value.StartsWith('{')).Distinct(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Category", "Windows")]
    public Task Rendered_resources_cards_hold_their_actions_and_meet_contrast() => ThemeContrastTests.OnSta(async () =>
    {
        var actions = new FakeActions { CanReleaseInactiveMemory = false };
        var monitor = new FakeMonitor { Report = Report() };
        var history = new FakeHistory { Result = new() { Success = false } };
        var vm = new ResourcesViewModel(monitor, actions, new ResourceReportBuilder(), history, new RecordingConfirmation());
        var view = new ResourcesView(vm);
        Window? window = null;
        try
        {
            await vm.AnalyzeCommand.ExecuteAsync(null);
            window = Show(view);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();

            Assert.DoesNotContain(Descendants<Button>(view), button => button.IsVisible && Equals(button.Content, "RETOUR ACCUEIL"));
            foreach (var (summary, action) in new[]
            {
                ("MemorySummaryText", "ReleaseInactiveMemoryButton"),
                ("SessionSummaryText", "RestartExplorerButton")
            })
            {
                var summaryCard = FindCard(Assert.IsType<TextBlock>(view.FindName(summary)));
                var actionCard = FindCard(Assert.IsType<Button>(view.FindName(action)));
                Assert.NotNull(summaryCard);
                Assert.Same(summaryCard, actionCard);
            }

            var blocks = Descendants<TextBlock>(view).Where(IsVisibleText).ToArray();
            Assert.Same(view.FindResource("VirgilPageTitle"), Assert.Single(blocks, block => block.Text == "RESSOURCES SYSTÈME").Style);
            var item = Assert.Single(vm.Items);
            var processes = Assert.IsType<ItemsControl>(view.FindName("ProcessesPanel"));
            var card = Assert.Single(Descendants<Border>(processes),
                border => ReferenceEquals(border.DataContext, item) && ReferenceEquals(border.Style, view.FindResource("VirgilHudCard")));
            var title = Assert.Single(Descendants<TextBlock>(card),
                block => ReferenceEquals(block.DataContext, item) && block.Text == item.Header);
            Assert.Same(view.FindResource("VirgilBodyStrong"), title.Style);
            Assert.Equal(FontWeights.SemiBold, title.FontWeight);

            var measurements = blocks.Select(Measure).ToArray();
            var minimum = measurements.MinBy(measurement => measurement.Ratio);
            output.WriteLine($"Contraste minimum Ressources ({measurements.Length} textes) : {minimum.Message}");
            var failures = measurements.Where(measurement => measurement.Ratio < 4.5).ToArray();
            Assert.True(failures.Length == 0, string.Join(Environment.NewLine, failures.Select(measurement => measurement.Message)));
            Assert.Empty(actions.Calls);
            Assert.Equal(0, actions.SkipCalls);
            Assert.False(vm.IsValidationOpen);
            Assert.False(vm.IsReportOpen);
        }
        finally
        {
            Mouse.OverrideCursor = null;
            window?.Close();
        }
    });

    [Fact]
    public void Resources_process_actions_and_validation_attributes_are_unchanged()
    {
        var root = Load();
        Attributes(root,
            """
            x:Class="Virgil.App.Views.ResourcesView"
            MinWidth="0"
            MinHeight="0"
            KeyboardNavigation.TabNavigation="Continue"
            FocusManager.IsFocusScope="True"
            """);
        Attributes(Named(root, "ResourcesScrollViewer"),
            """
            x:Name="ResourcesScrollViewer"
            VerticalScrollBarVisibility="Auto"
            HorizontalScrollBarVisibility="Disabled"
            Focusable="False"
            ClipToBounds="True"
            """);
        Attributes(Named(root, "AnalyzeResourcesButton").Parent!,
            """
            KeyboardNavigation.TabNavigation="Continue"
            """);
        Attributes(Named(root, "AnalyzeResourcesButton"),
            """
            x:Name="AnalyzeResourcesButton"
            IsEnabled="{Binding IsIdle}"
            Content="ANALYSER RESSOURCES"
            Style="{StaticResource VirgilPrimaryButton}"
            MinWidth="190"
            Margin="0,0,8,8"
            AutomationProperties.Name="Analyser les ressources"
            Command="{Binding AnalyzeCommand}"
            """);
        Attributes(Named(root, "HeavyProcessesButton"),
            """
            x:Name="HeavyProcessesButton"
            IsEnabled="{Binding IsIdle}"
            Content="PROCESSUS LOURDS"
            Style="{StaticResource VirgilPrimaryButton}"
            MinWidth="160"
            Margin="0,0,8,8"
            AutomationProperties.Name="Afficher les processus lourds"
            Command="{Binding HeavyProcessesCommand}"
            """);
        Attributes(Named(root, "ReleaseInactiveMemoryButton"),
            """
            x:Name="ReleaseInactiveMemoryButton"
            IsEnabled="{Binding IsIdle}"
            Content="{Binding ReleaseInactiveMemoryLabel}"
            Style="{StaticResource VirgilSecondaryButton}"
            MinWidth="210"
            AutomationProperties.Name="Qu'est-ce que la mémoire inactive ?"
            Command="{Binding ReleaseInactiveMemoryCommand}"
            """, "Margin", "HorizontalAlignment");
        Attributes(Named(root, "RestartExplorerButton"),
            """
            x:Name="RestartExplorerButton"
            IsEnabled="{Binding IsIdle}"
            Content="RELANCER EXPLORER"
            Style="{StaticResource VirgilSecondaryButton}"
            MinWidth="160"
            AutomationProperties.Name="Relancer Explorer Windows"
            Command="{Binding RestartExplorerCommand}"
            """, "Margin", "HorizontalAlignment");
        Attributes(Named(root, "ViewResourcesReportButton"),
            """
            x:Name="ViewResourcesReportButton"
            Content="VOIR LE RAPPORT"
            Style="{StaticResource VirgilSecondaryButton}"
            MinWidth="145"
            Margin="0,0,8,8"
            IsEnabled="{Binding IsReportButtonEnabled}"
            AutomationProperties.Name="Voir le rapport ressources"
            Command="{Binding ViewReportCommand}"
            """);
        Attributes(With(root, "Content", "OUVRIR EMPLACEMENT"),
            """
            Content="OUVRIR EMPLACEMENT"
            Command="{Binding OpenLocationCommand}"
            Style="{StaticResource VirgilSecondaryButton}"
            MinWidth="125"
            Margin="0,0,8,6"
            Visibility="{Binding CanOpenLocation, Converter={StaticResource BoolToVisibility}}"
            """);
        Attributes(With(root, "Content", "FERMER PROPREMENT"),
            """
            Content="FERMER PROPREMENT"
            Command="{Binding CloseGracefullyCommand}"
            Style="{StaticResource VirgilPrimaryButton}"
            MinWidth="125"
            Margin="0,0,8,6"
            Visibility="{Binding CanCloseGracefully, Converter={StaticResource BoolToVisibility}}"
            """);
        Attributes(With(root, "Content", "FORCER FERMETURE"),
            """
            Content="FORCER FERMETURE"
            Command="{Binding ForceCloseCommand}"
            Style="{StaticResource VirgilSecondaryButton}"
            MinWidth="125"
            Margin="0,0,8,6"
            Visibility="{Binding CanForceClose, Converter={StaticResource BoolToVisibility}}"
            """);
        Attributes(With(root, "Content", "IGNORER"),
            """
            Content="IGNORER"
            Command="{Binding IgnoreCommand}"
            Style="{StaticResource VirgilSecondaryButton}"
            MinWidth="125"
            Margin="0,0,8,6"
            """);
        Attributes(Named(root, "ExecuteResourceActionButton"),
            """
            x:Name="ExecuteResourceActionButton"
            Content="{Binding ExecuteActionLabel}"
            Style="{StaticResource VirgilPrimaryButton}"
            AutomationProperties.Name="Exécuter l action ressources"
            Command="{Binding ExecuteDecisionCommand}"
            """);
        Attributes(With(root, "Content", "PASSER"),
            """
            Content="PASSER"
            Style="{StaticResource VirgilSecondaryButton}"
            Margin="10,0,0,0"
            AutomationProperties.Name="Passer cette action"
            Command="{Binding SkipDecisionCommand}"
            """);
        Attributes(With(root, "Content", "ANNULER TOUT"),
            """
            Content="ANNULER TOUT"
            Style="{StaticResource VirgilSecondaryButton}"
            Margin="10,0,0,0"
            AutomationProperties.Name="Annuler l action ressources"
            Command="{Binding CancelDecisionCommand}"
            """);
        Attributes(Named(root, "CloseResourcesReportButton"),
            """
            x:Name="CloseResourcesReportButton"
            Grid.Row="2"
            Content="FERMER"
            Style="{StaticResource VirgilSecondaryButton}"
            HorizontalAlignment="Right"
            AutomationProperties.Name="Fermer le rapport ressources"
            Command="{Binding CloseReportCommand}"
            """);

        var processes = Named(root, "ProcessesPanel");
        Attributes(processes,
            """
            x:Name="ProcessesPanel"
            ItemsSource="{Binding Items}"
            IsEnabled="{Binding IsIdle}"
            KeyboardNavigation.TabNavigation="Continue"
            """);
        Attributes(Assert.Single(Nodes(processes, "Border")),
            """
            Style="{StaticResource VirgilHudCard}"
            Margin="0,0,0,8"
            """);
        Attributes(With(processes, "Text", "{Binding UsageLine}"),
            """
            Text="{Binding UsageLine}"
            Style="{StaticResource VirgilHudSecondaryText}"
            TextWrapping="Wrap"
            Margin="0,3,0,0"
            """);
        Attributes(With(processes, "Text", "{Binding PublisherLine}"),
            """
            Text="{Binding PublisherLine}"
            Style="{StaticResource VirgilHudSecondaryText}"
            TextWrapping="Wrap"
            Margin="0,3,0,0"
            """);
        Attributes(With(processes, "Text", "{Binding UserMessage}"),
            """
            Text="{Binding UserMessage}"
            Style="{StaticResource VirgilHudSecondaryText}"
            TextWrapping="Wrap"
            Margin="0,3,0,0"
            """);
        var processActions = Assert.Single(Nodes(processes, "WrapPanel"));
        Attributes(processActions,
            """
            Margin="0,8,0,0"
            """);
        Assert.Equal(new[] { "OUVRIR EMPLACEMENT", "FERMER PROPREMENT", "FORCER FERMETURE", "IGNORER" },
            processActions.Elements().Select(node => (string?)node.Attribute("Content")));

        var notice = With(root, "Text", "{Binding ProcessesNotice}");
        var noticeCard = notice.Parent!;
        Assert.Equal("Border", noticeCard.Name.LocalName);
        Attributes(notice,
            """
            Text="{Binding ProcessesNotice}"
            Style="{StaticResource VirgilHudSecondaryText}"
            TextWrapping="Wrap"
            Margin="0,3,0,0"
            """);
        Attributes(noticeCard,
            """
            Margin="0,0,0,8"
            """);
        var style = XElement.Parse("""
            <Border.Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                <Style TargetType="Border" BasedOn="{StaticResource VirgilHudCard}">
                    <Setter Property="Visibility" Value="Visible" />
                    <Style.Triggers>
                        <DataTrigger Binding="{Binding ProcessesNotice}" Value="">
                            <Setter Property="Visibility" Value="Collapsed" />
                        </DataTrigger>
                    </Style.Triggers>
                </Style>
            </Border.Style>
            """);
        style.Attributes().Where(attribute => attribute.IsNamespaceDeclaration).Remove();
        Assert.True(XNode.DeepEquals(style, Assert.Single(Nodes(noticeCard, "Border.Style"))),
            "Le style local de l’avis des processus a changé.");

        Attributes(Named(root, "ProcessListHeading"),
            """
            x:Name="ProcessListHeading"
            Text="PROCESSUS PRINCIPAUX"
            Style="{StaticResource VirgilHudSectionTitle}"
            Margin="0,8,0,6"
            """);
        Attributes(Named(root, "ResourceValidationOverlay"),
            """
            x:Name="ResourceValidationOverlay"
            Panel.ZIndex="20"
            Visibility="{Binding IsValidationOpen, Converter={StaticResource BoolToVisibility}}"
            FocusManager.IsFocusScope="True"
            KeyboardNavigation.TabNavigation="Cycle"
            """, "Background");
        Attributes(Named(root, "ResourcesReportOverlay"),
            """
            x:Name="ResourcesReportOverlay"
            Panel.ZIndex="30"
            Visibility="{Binding IsReportOpen, Converter={StaticResource BoolToVisibility}}"
            FocusManager.IsFocusScope="True"
            KeyboardNavigation.TabNavigation="Cycle"
            """, "Background");
        Attributes(Named(root, "ValidationDetailsText"),
            """
            x:Name="ValidationDetailsText"
            Text="{Binding ValidationDetails}"
            Style="{StaticResource VirgilHudSecondaryText}"
            TextWrapping="Wrap"
            Margin="0,4,0,12"
            """);
        Attributes(Named(root, "ValidationSafetyText"),
            """
            x:Name="ValidationSafetyText"
            Text="{Binding ValidationSafety}"
            Style="{StaticResource VirgilHudSecondaryText}"
            TextWrapping="Wrap"
            """);
        Attributes(Named(root, "ResourcesReportText"),
            """
            x:Name="ResourcesReportText"
            Text="{Binding ReportText}"
            Style="{StaticResource VirgilHudSecondaryText}"
            TextWrapping="Wrap"
            """);
        Attributes(With(root, "Text", "Aucune fermeture automatique. Processus critiques bloqués. Aucun redémarrage forcé."),
            """
            Text="Aucune fermeture automatique. Processus critiques bloqués. Aucun redémarrage forcé."
            Style="{StaticResource VirgilHudSecondaryText}"
            TextWrapping="Wrap"
            Margin="0,4,0,0"
            """);
        var execute = Named(root, "ExecuteResourceActionButton");
        var decisions = execute.Parent!;
        Assert.Equal("StackPanel", decisions.Name.LocalName);
        Attributes(decisions,
            """
            Grid.Row="2"
            Grid.ColumnSpan="2"
            Orientation="Horizontal"
            HorizontalAlignment="Right"
            """);
        Assert.Equal(new[] { execute, With(root, "Content", "PASSER"), With(root, "Content", "ANNULER TOUT") },
            decisions.Elements());
        Assert.Contains(execute, Named(root, "ResourceValidationOverlay").Descendants());
        Assert.Contains(Named(root, "CloseResourcesReportButton"), Named(root, "ResourcesReportOverlay").Descendants());
        Assert.DoesNotContain(root.DescendantsAndSelf().Attributes(), attribute => attribute.Name.LocalName == "Click");
    }

    [Fact]
    public void Resources_keep_virgil_faces()
    {
        var root = Load();
        var faces = Nodes(root, "VirgilCoreControl").ToArray();
        var mini = Named(root, "ResourcesMiniCore");
        var validation = Named(root, "ValidationCore");
        Assert.Equal(new[] { mini, validation }, faces);
        Attributes(mini,
            """
            x:Name="ResourcesMiniCore"
            Width="72"
            Height="72"
            AnimationDetailLevel="Compact"
            AutomationProperties.Name="Mini noyau Virgil ressources"
            """);
        Attributes(validation,
            """
            x:Name="ValidationCore"
            Width="72"
            Height="72"
            AnimationDetailLevel="Compact"
            IsHitTestVisible="False"
            AutomationProperties.Name="Mini noyau validation ressources"
            """);
        Assert.Equal("Grid", mini.Parent!.Name.LocalName);
        Assert.Contains(Named(root, "ResourcesStatusText"), mini.Parent.Descendants());
        Assert.Contains(validation, Named(root, "ResourceValidationOverlay").Descendants());
        Assert.DoesNotContain(Nodes(root, "DataTemplate"), node =>
            ((string?)node.Attribute("DataType"))?.Contains("String", StringComparison.Ordinal) == true);
    }

    private static XElement Load() => XDocument.Load(Path.Combine(TestRepositoryRoot.FindRepositoryRoot(),
        "src", "Virgil.App", "Views", "ResourcesView.xaml")).Root!;

    private static IEnumerable<XElement> Nodes(XElement root, string name) =>
        root.Descendants().Where(node => node.Name.LocalName == name);

    private static XElement Named(XElement root, string name) =>
        Assert.Single(root.Descendants(), node => (string?)node.Attribute(Xaml + "Name") == name);

    private static XElement With(XElement root, string attribute, string value, XElement? parent = null) =>
        Assert.Single((parent ?? root).Descendants(), node => (string?)node.Attribute(attribute) == value);

    private static void Attributes(XElement element, string expected, params string[] excluded)
    {
        var expectedAttributes = XElement.Parse($"<Expected xmlns:x=\"{Xaml}\" {expected} />").Attributes();
        static IEnumerable<string> Pairs(IEnumerable<XAttribute> attributes) =>
            attributes.Where(attribute => !attribute.IsNamespaceDeclaration)
                .Select(attribute => $"{attribute.Name}={attribute.Value}").Order(StringComparer.Ordinal);
        Assert.Equal(Pairs(expectedAttributes), Pairs(element.Attributes().Where(attribute => !excluded.Contains(attribute.Name.LocalName))));
    }

    private static void AssertValues(string expected, IEnumerable<string> actual) =>
        Assert.Equal(expected.ReplaceLineEndings("\n").Split('\n').Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));

    private static Border? FindCard(DependencyObject element)
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is Border border && ReferenceEquals(border.Style, border.FindResource("VirgilHudCard")))
                return border;
        return null;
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

    private static bool IsVisibleText(TextBlock b) => b.IsVisible && b.ActualWidth > 0 && b.ActualHeight > 0 && !string.IsNullOrWhiteSpace(b.Text);

    private static (double Ratio, string Message) Measure(TextBlock block)
    {
        Assert.IsType<SolidColorBrush>(block.Foreground);
        var foreground = ((SolidColorBrush)block.Foreground).Color;
        var background = ((SolidColorBrush)Application.Current.FindResource("App.BackgroundBrush")).Color;
        for (DependencyObject? node = block; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            Brush? brush = node switch { Border b => b.Background, Panel p => p.Background, Control c => c.Background, TextBlock t => t.Background, _ => null };
            if (brush is SolidColorBrush solid && solid.Color.A == 255 && solid.Opacity == 1)
            { background = solid.Color; break; }
        }
        // Composition sRGB du foreground effectif, y compris son canal alpha et l'opacité héritée.
        var opacity = ((Brush)block.Foreground).Opacity * foreground.A / 255d;
        for (DependencyObject? node = block; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is UIElement element) opacity *= element.Opacity;
        byte Blend(byte fg, byte bg) => (byte)Math.Round(fg * opacity + bg * (1 - opacity));
        foreground = Color.FromRgb(Blend(foreground.R, background.R), Blend(foreground.G, background.G), Blend(foreground.B, background.B));
        var ratio = ContrastChecker.Ratio(foreground, background);
        return (ratio, $"« {block.Text} » : {foreground} / {background} = {ratio:F2}:1");
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static ResourceAnalysisReport Report()
    {
        var process = new ProcessResourceInfo
        {
            ProcessId = 7, Name = "Bloc-notes", Path = "bloc-notes.exe", Publisher = "Editeur",
            WorkingSetBytes = 1024 * 1024, CpuPercent = 1.5, Status = ProcessResourceStatus.Heavy,
            CanCloseGracefully = true, CanForceClose = true, UserMessage = "Application utilisateur"
        };
        return new()
        {
            Duration = TimeSpan.FromSeconds(2.5), AverageCpuPercent = 12.5, MaximumCpuPercent = 25,
            AverageMemoryPercent = 50, MaximumMemoryPercent = 60, CpuHealth = ResourceHealthLevel.Stable,
            MemoryHealth = ResourceHealthLevel.Watch, OverallHealth = ResourceHealthLevel.Watch,
            TopMemoryProcesses = new[] { process }, Recommendations = new[] { "Examiner la RAM" },
            Samples = new[] { new ResourceSample { TotalMemoryBytes = 4UL * 1024 * 1024 * 1024,
                UsedMemoryBytes = 2UL * 1024 * 1024 * 1024, Uptime = TimeSpan.FromDays(8) + TimeSpan.FromHours(3), ProcessCount = 42 } }
        };
    }

    // Deliberately do not report progress: Progress<T> posts callbacks asynchronously.
    private sealed class FakeMonitor : IResourceMonitoringService
    {
        public ResourceAnalysisReport Report { get; set; } = new();
        public ResourceAnalysisRequest? Request { get; private set; }
        public int Calls { get; private set; }
        public Func<CancellationToken, Task<ResourceAnalysisReport>>? Handler { get; set; }
        public Task<ResourceAnalysisReport> AnalyzeAsync(ResourceAnalysisRequest request, IProgress<ResourceProgress>? progress, CancellationToken cancellationToken)
        {
            Calls++;
            Request = request;
            return Handler?.Invoke(cancellationToken) ?? Task.FromResult(Report);
        }
    }

    private sealed class FakeActions : IProcessActionService
    {
        public bool CanReleaseInactiveMemory { get; set; }
        public List<(ProcessActionKind Action, ProcessResourceInfo? Target, ConfirmedPlan? Plan)> Calls { get; } = new();
        public int SkipCalls { get; private set; }
        public ProcessActionResult Result { get; set; } = new() { Status = ProcessActionStatus.Completed, Summary = "Terminé" };
        public Exception? Exception { get; set; }
        public Task<ProcessActionResult> ExecuteAsync(ProcessActionKind action, ProcessResourceInfo? target, ConfirmedPlan? plan, CancellationToken cancellationToken)
        {
            Calls.Add((action, target, plan));
            return Exception is null ? Task.FromResult(Result with { Action = action }) : Task.FromException<ProcessActionResult>(Exception);
        }
        public ProcessActionResult Skip(ProcessActionKind action, string target)
        {
            SkipCalls++;
            throw new InvalidOperationException("No service call is allowed for an abandoned confirmation.");
        }
    }

    private sealed class FakeHistory : IReportHistoryService
    {
        public ReportSaveResult Result { get; set; } = new() { Success = true };
        public ReportEntry? Saved { get; private set; }
        public int Calls { get; private set; }
        public Task<ReportSaveResult> SaveAsync(ReportEntry report, CancellationToken cancellationToken)
        {
            Calls++;
            Saved = report;
            return Task.FromResult(Result);
        }
        public Task<ReportHistoryLoadResult> LoadAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ReportEntry?> GetLatestAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ReportEntry?> GetAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
