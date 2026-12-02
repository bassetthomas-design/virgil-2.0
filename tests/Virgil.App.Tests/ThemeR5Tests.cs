using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using Virgil.App.Views;
using Virgil.Contracts.Applications;
using Xunit;
using Xunit.Abstractions;

namespace Virgil.Tests;

public sealed class ThemeR5Tests(ITestOutputHelper output)
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Fact]
    public void Applications_filter_is_a_flat_segment_row_and_sort_stays_a_list()
    {
        var root = ApplicationsViewModelTests.ReadXaml().Root!;
        var filter = Named(root, "ApplicationFilterBox");
        Assert.Equal(Presentation + "ListBox", filter.Name);
        var sort = Assert.Single(root.Descendants(Presentation + "ComboBox"));
        AssertAttributes(sort, "SelectedValuePath=Content", "SelectedValue={Binding SelectedSort}", "AutomationProperties.Name=Trier les applications", "HorizontalAlignment=Left", "MinWidth=180", "Margin=0,8,0,8");
        var choices = sort.Elements().ToArray();
        Assert.Equal(new[] { "Nom", "Taille", "Date d’installation" }, choices.Select(c => (string?)c.Attribute("Content")));
        AssertAttributes(choices[0], "Content=Nom");
        AssertAttributes(choices[1], "Content=Taille");
        AssertAttributes(choices[2], "Content=Date d’installation");
        Assert.All(choices, choice => Assert.Equal(Presentation + "ComboBoxItem", choice.Name));
        AssertAttributes(filter, "Name=ApplicationFilterBox", "Margin=0,0,0,8", "SelectedValuePath=Content",
            "SelectedValue={Binding SelectedFilter}", "IsEnabled={Binding IsIdle}", "AutomationProperties.Name=Filtrer les applications");
        var template = Assert.Single(filter.Element(Presentation + "ListBox.Template")!.Elements());
        Assert.Equal(Presentation + "ControlTemplate", template.Name);
        AssertAttributes(template, "TargetType=ListBox");
        Assert.Equal(Presentation + "ItemsPresenter", Assert.Single(template.Elements()).Name);
        var panelTemplate = Assert.Single(filter.Element(Presentation + "ListBox.ItemsPanel")!.Elements());
        Assert.Equal(Presentation + "ItemsPanelTemplate", panelTemplate.Name);
        var panel = Assert.Single(panelTemplate.Elements());
        Assert.Equal(Presentation + "WrapPanel", panel.Name);
        AssertAttributes(panel, "Orientation=Horizontal");
        var segments = filter.Elements(Presentation + "ListBoxItem").ToArray();
        Assert.Equal(new[] { "Applications", "Jeux", "Store", "Système" }, segments.Select(s => (string?)s.Attribute("Content")));
        Assert.All(segments, segment => AssertAttributes(segment, $"Content={segment.Attribute("Content")!.Value}"));

        var search = Named(root, "ApplicationSearchBox");
        Assert.Equal("2", (string?)search.Attribute("Grid.ColumnSpan"));
        Assert.Equal(Presentation + "Grid", search.Parent!.Name);
        Assert.Same(filter, search.Parent.ElementsAfterSelf().First());
        var expander = Assert.Single(root.Descendants(Presentation + "Expander"));
        Assert.Equal("Composants système (protégés)", (string?)expander.Attribute("Header"));
        Assert.Equal("False", (string?)expander.Attribute("IsExpanded"));
        AssertAttributes(Assert.Single(expander.Elements(Presentation + "ItemsControl")), "ItemsSource={Binding ProtectedEntries}");
    }

    [Fact]
    public void Applications_uses_theme_scale_and_scrims_and_drops_back_button()
    {
        var root = ApplicationsViewModelTests.ReadXaml().Root!;
        var attributes = root.DescendantsAndSelf().Attributes().ToArray();
        var invalid = attributes.Where(a => a.Name.LocalName is "FontSize" or "FontWeight" or "FontStyle" or "FontFamily"
            || ((a.Name.LocalName is "Background" or "Foreground" or "BorderBrush" or "Fill" or "Stroke")
                && !a.Value.StartsWith('{')));
        Assert.True(!invalid.Any(), string.Join(Environment.NewLine, invalid.Select(a => $"{a.Parent!.Name.LocalName} {a}")));
        Assert.Equal("{StaticResource VirgilPageTitle}", (string?)By(root, "Text", "Applications").Attribute("Style"));
        foreach (var title in new[] { Named(root, "DetailsTitleText"),
            By(root, "Text", "RAPPORT APPLICATIONS"), By(root, "Text", "{Binding ConfirmationTitle}") })
        {
            Assert.Equal("{StaticResource VirgilSubtitle}", (string?)title.Attribute("Style"));
        }

        var icon = By(root, "Text", "▦");
        Assert.Equal("{StaticResource VirgilHudMetric}", (string?)icon.Attribute("Style"));
        Assert.Equal("{DynamicResource App.TextSecondaryBrush}", (string?)icon.Attribute("Foreground"));
        foreach (var overlay in new[] { Named(root, "ApplicationDetailsOverlay"), Named(root, "ApplicationsReportOverlay"), Confirmation(root) })
        {
            Assert.Equal(Presentation + "Grid", overlay.Name);
            Assert.Equal("{DynamicResource App.OverlayScrimBrush}", (string?)overlay.Attribute("Background"));
        }

        Assert.DoesNotContain(attributes, a => a.Value.Contains("ReturnHome", StringComparison.OrdinalIgnoreCase)
            || a.Value.Contains("retour", StringComparison.OrdinalIgnoreCase));
        string[] names =
        [
            "AnalyzeApplicationsButton",
            "ApplicationDetailsOverlay",
            "ApplicationFilterBox",
            "ApplicationSearchBox",
            "ApplicationsListPanel",
            "ApplicationsMiniCore",
            "ApplicationsReportDetailsText",
            "ApplicationsReportErrorsText",
            "ApplicationsReportOverlay",
            "ApplicationsReportSummaryText",
            "ApplicationsStatusText",
            "CloseApplicationsReportButton",
            "CloseDetailsButton",
            "DetailsBodyText",
            "DetailsCommandText",
            "DetailsCore",
            "DetailsRemnantsPanel",
            "DetailsSafetyText",
            "DetailsTitleText",
            "InventorySummaryText",
            "LaunchUninstallButton",
            "OpenApplicationLocationButton",
            "RiskSummaryText",
            "UninstallBlockedReasonText",
            "ViewApplicationsReportButton",
        ];
        Assert.Equal(names, attributes.Where(a => a.Name == Xaml + "Name").Select(a => a.Value).Order(StringComparer.Ordinal));
        string[] labels =
        [
            "ANALYSER LES APPLICATIONS",
            "APPLICATIONS",
            "Analyser les applications",
            "Annuler",
            "Applications",
            "Applications Store du compte actuel : retrait officiel après confirmation renforcée.",
            "Aucune suppression automatique. Aucun dossier d'application supprimé directement.",
            "COMMANDE OFFICIELLE",
            "Composants système (protégés)",
            "Date d’installation",
            "DÉTAILS",
            "Désinstaller la sélection",
            "ERREURS",
            "FERMER",
            "Fermer détails application",
            "Fermer rapport applications",
            "Filtrer les applications",
            "GARDE-FOUS",
            "INVENTAIRE",
            "Je confirme",
            "Jeux",
            "Lancer le désinstallateur officiel",
            "Mini noyau Virgil applications",
            "Mini noyau détails applications",
            "Nom",
            "Ouvrir emplacement application",
            "Passer le prochain élément",
            "RAPPORT APPLICATIONS",
            "RESTES APRÈS DÉSINSTALLATION",
            "RISQUE",
            "Rechercher une application",
            "STORE",
            "Store",
            "Système",
            "Sélectionner cette application",
            "Taille",
            "Trier les applications",
            "VIRGIL",
            "VOIR LE RAPPORT",
            "Voir le rapport applications",
            "▦",
        ];
        Assert.Equal(labels, attributes.Where(a => (a.Name.LocalName is "Content" or "Text" or "Header" or "Title"
            or "AutomationProperties.Name") && !a.Value.StartsWith('{')).Select(a => a.Value).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Category", "Windows")]
    public Task Rendered_filter_segments_drive_the_same_filter_and_meet_contrast() => ThemeContrastTests.OnSta(async () =>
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
        await fixture.Analyze();
        var view = new ApplicationsView(fixture.Vm);
        var window = Show(view);
        try
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var filter = Assert.IsType<ListBox>(view.FindName("ApplicationFilterBox"));
            Assert.Equal(4, filter.Items.Count);
            Assert.Equal("Applications", Assert.IsType<ListBoxItem>(filter.SelectedItem).Content);
            filter.SelectedIndex = 2;
            Assert.Equal("Store", fixture.Vm.SelectedFilter);
            fixture.Vm.SelectedFilter = "Jeux";
            Assert.Equal("Jeux", Assert.IsType<ListBoxItem>(filter.SelectedItem).Content);
            fixture.Vm.SelectedFilter = "TOUT";
            Assert.Equal(-1, filter.SelectedIndex);
            Assert.Equal("TOUT", fixture.Vm.SelectedFilter);
            fixture.Vm.SelectedFilter = "Applications";
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();

            var blocks = Descendants<TextBlock>(view)
                .Where(b => b.IsVisible && b.ActualWidth > 0 && b.ActualHeight > 0 && !string.IsNullOrWhiteSpace(b.Text))
                .ToArray();
            Assert.Contains(blocks, b => b.Text == safe.DisplayName);
            Assert.Contains(blocks, b => b.Text == "▦");
            var measurements = blocks.Select(Measure).OrderBy(m => m.Ratio).ToArray();
            output.WriteLine($"Contraste minimum Applications : {measurements[0].Message} (n={measurements.Length})");
            var failures = measurements.Where(m => m.Ratio < 4.5).Select(m => m.Message).ToArray();
            Assert.True(failures.Length == 0, string.Join(Environment.NewLine, failures));
            Assert.Empty(fixture.Runner.Requests);
            Assert.Empty(fixture.Dialog.Calls);
            Assert.False(fixture.Vm.IsDetailsOpen);
            Assert.False(fixture.Vm.IsConfirmationOpen);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Applications_uninstall_and_selection_path_attributes_are_unchanged()
    {
        var root = ApplicationsViewModelTests.ReadXaml().Root!;
        var sort = Assert.Single(root.Descendants(Presentation + "ComboBox"), e => (string?)e.Attribute("SelectedValue") == "{Binding SelectedSort}");
        var expander = Assert.Single(root.Descendants(Presentation + "Expander"));
        var card = By(root, "DataType", "{x:Type vm:ApplicationItemViewModel}");
        var batch = By(root, "Content", "Désinstaller la sélection");
        var launch = Named(root, "LaunchUninstallButton");
        var details = Named(root, "ApplicationDetailsOverlay");
        var confirmation = Confirmation(root);
        var accept = By(root, "Content", "Je confirme");

        Assert.Equal(Presentation + "UserControl", root.Name);
        AssertGuardAttributes(root, "Class=Virgil.App.Views.ApplicationsView", "MinWidth=0", "MinHeight=0", "KeyboardNavigation.TabNavigation=Continue", "FocusManager.IsFocusScope=True");
        AssertGuardAttributes(Assert.Single(root.Descendants(), e => e.Name.LocalName == "OperationProgressPanel"), "DataContext={Binding Operation}", "CancelAutomationId=ApplicationsCancelButton");
        AssertGuardAttributes(batch, "Content=Désinstaller la sélection", "Command={Binding UninstallSelectionCommand}", "IsEnabled={Binding IsIdle}");
        AssertGuardAttributes(batch.Parent!);
        AssertGuardAttributes(sort, "SelectedValuePath=Content", "SelectedValue={Binding SelectedSort}", "AutomationProperties.Name=Trier les applications", "HorizontalAlignment=Left", "MinWidth=180");
        AssertGuardAttributes(expander, "Header=Composants système (protégés)", "IsExpanded=False");
        AssertGuardAttributes(Assert.Single(expander.Elements()), "ItemsSource={Binding ProtectedEntries}");
        AssertGuardAttributes(By(root, "Text", "{Binding SelectionSummary}"), "Text={Binding SelectionSummary}");
        AssertGuardAttributes(By(root, "Content", "Passer le prochain élément"), "Content=Passer le prochain élément", "Command={Binding SkipNextCommand}");
        AssertGuardAttributes(Assert.Single(card.Descendants(Presentation + "CheckBox")), "IsChecked={Binding IsSelected}", "IsEnabled={Binding CanSelect}", "AutomationProperties.Name=Sélectionner cette application", "VerticalAlignment=Center");
        AssertGuardAttributes(Assert.Single(card.Descendants(Presentation + "Image")), "Source={Binding IconBytes, Converter={StaticResource ApplicationIcon}}", "Width=40", "Height=40");
        AssertGuardAttributes(By(card, "Content", "DÉTAILS"), "Content=DÉTAILS", "Command={Binding DetailsCommand}", "MinWidth=110");
        AssertGuardAttributes(By(card, "Content", "{Binding LocationLabel}"), "Content={Binding LocationLabel}", "Command={Binding OpenLocationCommand}", "Visibility={Binding IsLocationVisible, Converter={StaticResource BoolVisibility}}", "MinWidth=110");
        AssertGuardAttributes(details, true, "Name=ApplicationDetailsOverlay", "Panel.ZIndex=20", "Visibility={Binding IsDetailsOpen, Converter={StaticResource BoolVisibility}}", "FocusManager.IsFocusScope=True", "KeyboardNavigation.TabNavigation=Cycle");
        AssertGuardAttributes(confirmation, true, "Panel.ZIndex=40", "Visibility={Binding IsConfirmationOpen, Converter={StaticResource BoolVisibility}}", "KeyboardNavigation.TabNavigation=Cycle");
        AssertGuardAttributes(launch, "Name=LaunchUninstallButton", "IsEnabled={Binding IsLaunchUninstallEnabled}", "Content={Binding LaunchUninstallLabel}", "AutomationProperties.Name=Lancer le désinstallateur officiel", "Command={Binding LaunchUninstallCommand}");
        AssertGuardAttributes(launch.Parent!);
        AssertGuardAttributes(launch.Parent!.Parent!, "Orientation=Horizontal", "HorizontalAlignment=Right", "KeyboardNavigation.TabNavigation=Continue");
        AssertGuardAttributes(By(root, "Content", "Annuler"), "Content=Annuler", "Command={Binding RefuseConfirmationCommand}");
        AssertGuardAttributes(accept, "Content=Je confirme", "Command={Binding AcceptConfirmationCommand}");
        AssertGuardAttributes(By(sort, "Content", "Nom"), "Content=Nom");
        AssertGuardAttributes(By(sort, "Content", "Taille"), "Content=Taille");
        AssertGuardAttributes(By(sort, "Content", "Date d’installation"), "Content=Date d’installation");
        AssertGuardAttributes(Named(root, "AnalyzeApplicationsButton"), "Name=AnalyzeApplicationsButton", "IsEnabled={Binding IsIdle}", "Content=ANALYSER LES APPLICATIONS", "MinWidth=210", "AutomationProperties.Name=Analyser les applications", "Command={Binding AnalyzeCommand}");
        AssertGuardAttributes(Named(root, "ViewApplicationsReportButton"), "Name=ViewApplicationsReportButton", "Content=VOIR LE RAPPORT", "MinWidth=145", "IsEnabled={Binding IsReportButtonEnabled}", "AutomationProperties.Name=Voir le rapport applications", "Command={Binding ViewReportCommand}");
        AssertGuardAttributes(Named(root, "ApplicationSearchBox"), "Name=ApplicationSearchBox", "MinHeight=32", "VerticalContentAlignment=Center", "Text={Binding SearchText, UpdateSourceTrigger=PropertyChanged}", "IsEnabled={Binding IsIdle}", "AutomationProperties.Name=Rechercher une application");
        AssertGuardAttributes(Named(root, "ApplicationsListPanel"), "Name=ApplicationsListPanel", "ItemsSource={Binding Entries}", "KeyboardNavigation.TabNavigation=Continue");
        AssertGuardAttributes(Named(root, "ApplicationsReportOverlay"), true, "Name=ApplicationsReportOverlay", "Panel.ZIndex=30", "Visibility={Binding IsReportOpen, Converter={StaticResource BoolVisibility}}", "FocusManager.IsFocusScope=True", "KeyboardNavigation.TabNavigation=Cycle");
        AssertGuardAttributes(Named(root, "UninstallBlockedReasonText"), "Name=UninstallBlockedReasonText", "Text={Binding UninstallBlockedReason}", "Visibility={Binding HasUninstallBlockedReason, Converter={StaticResource BoolVisibility}}", "MaxWidth=320", "TextWrapping=Wrap");
        AssertGuardAttributes(Named(root, "OpenApplicationLocationButton"), "Name=OpenApplicationLocationButton", "IsEnabled={Binding IsOpenApplicationLocationEnabled}", "Content={Binding OpenApplicationLocationLabel}", "AutomationProperties.Name=Ouvrir emplacement application", "Command={Binding OpenApplicationLocationCommand}");
        AssertGuardAttributes(Named(root, "CloseDetailsButton"), "Name=CloseDetailsButton", "Content=FERMER", "AutomationProperties.Name=Fermer détails application", "Command={Binding CloseDetailsCommand}");
        AssertGuardAttributes(Named(root, "DetailsBodyText"), "Name=DetailsBodyText", "Text={Binding DetailsBody}", "TextWrapping=Wrap");
        AssertGuardAttributes(Named(root, "DetailsCommandText"), "Name=DetailsCommandText", "Text={Binding DetailsCommand}", "TextWrapping=Wrap");
        AssertGuardAttributes(Named(root, "DetailsSafetyText"), "Name=DetailsSafetyText", "Text={Binding DetailsSafety}", "TextWrapping=Wrap");
        AssertGuardAttributes(Named(root, "DetailsRemnantsPanel"), "Name=DetailsRemnantsPanel", "ItemsSource={Binding Remnants}");
        AssertGuardAttributes(Named(root, "ApplicationsReportSummaryText"), "Name=ApplicationsReportSummaryText", "Text={Binding ReportSummary}", "TextWrapping=Wrap");
        AssertGuardAttributes(Named(root, "ApplicationsReportDetailsText"), "Name=ApplicationsReportDetailsText", "Text={Binding ReportDetails}", "TextWrapping=Wrap");
        AssertGuardAttributes(Named(root, "ApplicationsReportErrorsText"), "Name=ApplicationsReportErrorsText", "Text={Binding ReportErrors}", "TextWrapping=Wrap");
        AssertGuardAttributes(Named(root, "CloseApplicationsReportButton"), "Name=CloseApplicationsReportButton", "Content=FERMER", "HorizontalAlignment=Right", "AutomationProperties.Name=Fermer rapport applications", "Command={Binding CloseReportCommand}");
        Assert.Contains(details, launch.Ancestors());
        Assert.Contains(confirmation, accept.Ancestors());
    }

    [Fact]
    public void Applications_keeps_virgil_faces_and_card_templates()
    {
        var root = ApplicationsViewModelTests.ReadXaml().Root!;
        var faces = root.Descendants().Where(e => e.Name.LocalName == "VirgilCoreControl").ToArray();
        Assert.Equal(new[] { Named(root, "ApplicationsMiniCore"), Named(root, "DetailsCore") }, faces);
        AssertAttributes(Named(root, "ApplicationsMiniCore"), "Name=ApplicationsMiniCore", "Width=72", "Height=72", "AnimationDetailLevel=Compact", "AutomationProperties.Name=Mini noyau Virgil applications");
        AssertAttributes(Named(root, "DetailsCore"), "Name=DetailsCore", "Width=72", "Height=72", "AnimationDetailLevel=Compact", "IsHitTestVisible=False", "AutomationProperties.Name=Mini noyau détails applications");
        var textCard = Assert.Single(root.Element(Presentation + "UserControl.Resources")!.Elements(Presentation + "DataTemplate"),
            e => (string?)e.Attribute("DataType") == "{x:Type vm:ApplicationTextCardViewModel}");
        var remnants = Assert.Single(Named(root, "DetailsRemnantsPanel").Descendants(Presentation + "DataTemplate"));
        AssertTemplate(textCard, """
            <DataTemplate DataType="{x:Type vm:ApplicationTextCardViewModel}">
                <Border Style="{StaticResource VirgilHudCard}" Margin="0,0,0,8">
                    <TextBlock Text="{Binding Text}" Style="{StaticResource VirgilHudSecondaryText}" TextWrapping="Wrap" />
                </Border>
            </DataTemplate>
            """);
        AssertTemplate(remnants, """
            <DataTemplate DataType="{x:Type vm:ApplicationTextCardViewModel}">
                <TextBlock Text="{Binding Text}" Style="{StaticResource VirgilHudSecondaryText}" TextWrapping="Wrap" />
            </DataTemplate>
            """);
        Assert.DoesNotContain(root.Descendants(Presentation + "DataTemplate"),
            e => ((string?)e.Attribute("DataType"))?.Contains("String", StringComparison.Ordinal) == true);
    }

    private static void AssertTemplate(XElement actual, string expected)
    {
        var template = XElement.Parse(expected);
        foreach (var element in template.DescendantsAndSelf())
        {
            element.Name = Presentation + element.Name.LocalName;
        }
        Assert.True(XNode.DeepEquals(template, actual), $"Modèle attendu : {template}{Environment.NewLine}Modèle observé : {actual}");
    }

    private static XElement Named(XElement root, string name) =>
        Assert.Single(root.Descendants(), e => (string?)e.Attribute(Xaml + "Name") == name);

    private static XElement By(XElement root, string attribute, string value) =>
        Assert.Single(root.Descendants(), e => (string?)e.Attribute(attribute) == value);

    private static XElement Confirmation(XElement root) =>
        By(root, "Visibility", "{Binding IsConfirmationOpen, Converter={StaticResource BoolVisibility}}");

    private static void AssertAttributes(XElement element, params string[] expected)
    {
        var actual = element.Attributes().Where(a => !a.IsNamespaceDeclaration)
            .Select(a => $"{a.Name.LocalName}={a.Value}");
        Assert.Equal(expected.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
    }

    private static void AssertGuardAttributes(XElement element, params string[] expected) =>
        AssertGuardAttributes(element, false, expected);

    private static void AssertGuardAttributes(XElement element, bool overlay, params string[] expected)
    {
        var actual = element.Attributes().Where(a => !a.IsNamespaceDeclaration
            && a.Name.LocalName is not ("Style" or "Margin" or "Padding" or "Grid.Row" or "Grid.Column" or "Grid.ColumnSpan")
            && !(overlay && a.Name.LocalName == "Background"))
            .Select(a => $"{a.Name.LocalName}={a.Value}");
        Assert.Equal(expected.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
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

}
