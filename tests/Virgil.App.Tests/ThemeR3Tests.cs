using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using Virgil.App.ViewModels;
using Virgil.App.Views;
using Xunit;
using Xunit.Abstractions;

namespace Virgil.Tests;

public sealed class ThemeR3Tests(ITestOutputHelper output)
{
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const string Information = "Informations complémentaires (lecture seule)";
    private const string CategorySelection = "Sélectionner toute la catégorie";

    [Fact]
    public void Cleanup_has_one_nesting_level_without_duplicate_information_tabs()
    {
        var document = Load();
        var expanders = document.Descendants(Wpf + "Expander").ToArray();
        Assert.Equal(3, expanders.Length);
        var nested = Assert.Single(expanders, element => element.Ancestors(Wpf + "Expander").Any());
        Assert.Equal("Détails techniques", (string?)nested.Attribute("Header"));

        Assert.DoesNotContain(expanders, element => (string?)element.Attribute("Header") == Information);
        Assert.DoesNotContain(document.Descendants(), element =>
            (string?)element.Attribute("ItemsSource") == "{Binding AdditionalSections}");
        Assert.Empty(Quarantine(document).Ancestors(Wpf + "Expander"));
        Assert.Null(Quarantine(document).Attribute("Visibility"));
    }

    [Fact]
    public void Cleanup_uses_theme_scale_cards_and_scrim()
    {
        var document = Load();
        var invalid = document.Descendants().Attributes().Where(attribute => attribute.Name.LocalName switch
        {
            "FontSize" or "FontWeight" or "FontStyle" or "FontFamily" => true,
            "Background" or "Foreground" or "BorderBrush" or "Fill" or "Stroke" =>
                !attribute.Value.StartsWith('{') && attribute.Value != "Transparent",
            "CornerRadius" => !attribute.Value.StartsWith("{StaticResource App.CornerRadius.", StringComparison.Ordinal),
            _ => false
        }).Select(attribute => $"{attribute.Parent!.Name.LocalName} {attribute}").ToArray();
        Assert.True(invalid.Length == 0, string.Join(Environment.NewLine, invalid));

        AssertStyle(With(document, "TextBlock", "Text", "NETTOYAGE COMPLET GUIDÉ V2"), "VirgilPageTitle");
        AssertStyle(Named(document, "ValidationZoneTitleText"), "VirgilSubtitle");
        AssertStyle(With(document, "TextBlock", "Text", "RAPPORT NETTOYAGE"), "VirgilSubtitle");
        AssertStyle(Named(document, "ValidationReasonText"), "VirgilBodyStrong");
        var selection = With(document, "Button", "Content", "TOUT SÉLECTIONNER").Parent!;
        Assert.Equal(Wpf + "WrapPanel", selection.Name);
        Assert.Single(selection.Elements(Wpf + "Button"), button => (string?)button.Attribute("Content") == "TOUT DÉSÉLECTIONNER");
        var card = Assert.Single(selection.Ancestors(Wpf + "Border"));
        AssertStyle(card, "VirgilHudCard");
        Assert.Equal("1", (string?)card.Attribute("Grid.Row"));
        foreach (var binding in new[] { "Summary", "SafetySummary", "SelectionSummary" })
        {
            var block = Assert.Single(card.Descendants(Wpf + "TextBlock"), element =>
                (string?)element.Attribute("Text") == $"{{Binding {binding}}}");
            AssertStyle(block, binding == "Summary" ? "VirgilSubtitle" : "VirgilBodyText");
        }
        AssertStyle(Assert.Single(card.Descendants(Wpf + "TextBlock"), element =>
            ((string?)element.Attribute("Text"))?.StartsWith("La sélection globale", StringComparison.Ordinal) == true), "VirgilBodyText");

        foreach (var name in new[] { "ZoneValidationOverlay", "CleanupReportOverlay" })
            Assert.Equal("{DynamicResource App.OverlayScrimBrush}", (string?)Named(document, name).Attribute("Background"));

        var rowStyle = Assert.Single(document.Descendants(Wpf + "Style"), element =>
            (string?)element.Attribute(Xaml + "Key") == "CleanupRowContainer");
        Assert.Equal("{DynamicResource App.CardBrush}", SetterValue(rowStyle, "Background"));
        Assert.Equal("0,0,0,4", SetterValue(rowStyle, "Margin"));
        var triggers = rowStyle.Descendants(Wpf + "Trigger").ToArray();
        Assert.Collection(triggers,
            trigger => AssertBackgroundTrigger(trigger, "IsSelected", "App.ListSelectedBrush"),
            trigger => AssertBackgroundTrigger(trigger, "IsMouseOver", "App.ListHoverBrush"));
        Assert.Equal("{StaticResource App.CornerRadius.Control}",
            (string?)Assert.Single(rowStyle.Descendants(Wpf + "Border")).Attribute("CornerRadius"));

        var buttons = Quarantine(document).Descendants(Wpf + "Button").ToArray();
        Assert.Equal(4, buttons.Length);
        Assert.All(buttons, button => AssertStyle(button, "VirgilSecondaryButton"));
    }

    [Fact]
    public void Cleanup_drops_back_button_and_keeps_every_other_name_and_label()
    {
        var document = Load();
        Assert.DoesNotContain(document.Descendants().Attributes(), attribute =>
            attribute.Value.Contains("ReturnHome", StringComparison.OrdinalIgnoreCase) ||
            attribute.Value.Contains("retour", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(new[]
        {
            "AdvancedCleanupButton",
            "AnalyzeAgainButton",
            "AnalyzeZonesButton",
            "CancelAllButton",
            "CleanupConfirmationSummaryText",
            "CleanupContentRoot",
            "CleanupMiniCore",
            "CleanupReportOverlay",
            "CleanupReportText",
            "CleanupStatusText",
            "CloseCleanupReportButton",
            "ExecuteZoneButton",
            "LaunchCleanupButton",
            "ReportCore",
            "ReviewManualButton",
            "SkipZoneButton",
            "ValidationCore",
            "ValidationEffectText",
            "ValidationMetricsText",
            "ValidationNotTouchedText",
            "ValidationReasonText",
            "ValidationRootText",
            "ValidationWarningText",
            "ValidationZoneTitleText",
            "ViewCleanupReportButton",
            "ZoneValidationOverlay",
            "ZonesPanel"
        }, document.Descendants().Attributes(Xaml + "Name").Select(attribute => attribute.Value).Order(StringComparer.Ordinal));
        var labels = document.Descendants().Attributes()
            .Where(attribute => attribute.Name.LocalName is "Content" or "Text" or "Header" or "Title" or "AutomationProperties.Name")
            .Select(attribute => attribute.Value).Where(value => !value.StartsWith('{'))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        Assert.Equal(new[]
        {
            "ANALYSER NETTOYAGE COMPLET",
            "ANALYSER À NOUVEAU",
            "ANNULER TOUT",
            "AVERTISSEMENT",
            "Actualiser",
            "Afficher les éléments à revoir manuellement",
            "Analyser les zones de nettoyage",
            "Analyser à nouveau",
            "Anciens éléments mis en quarantaine par les versions précédentes de Virgil. Le Nettoyage supprime désormais directement et n'y ajoute plus rien : restaurez-les ou videz la quarantaine pour libérer l'espace.",
            "Annuler tout le nettoyage guidé",
            "CONFIRMER LA SÉLECTION",
            "Choix ligne par ligne : fichiers personnels",
            "Confirmation du dossier personnel",
            "Détails techniques",
            "EFFET",
            "Exécuter le nettoyage de cette zone",
            "FERMER",
            "Fermer le rapport nettoyage",
            "IGNORER",
            "La sélection globale et par catégorie exclut les dossiers personnels, les Téléchargements, Windows.old et les lignes non exécutables. « Tout sélectionner » coche aussi la Corbeille quand elle contient des éléments : son vidage est définitif et demande la confirmation renforcée.",
            "Lancer le nettoyage avancé guidé",
            "Lancer le nettoyage guidé",
            "Mini noyau Virgil nettoyage",
            "Mini noyau Virgil rapport nettoyage",
            "NETTOYAGE COMPLET GUIDÉ V2",
            "NETTOYER LA SÉLECTION",
            "NON TOUCHÉ",
            "OUVRIR L'EMPLACEMENT",
            "PASSER",
            "PRÉVISUALISATION",
            "Passer cette zone",
            "Pour vider toute la quarantaine, laissez la sélection vide.",
            "Quarantaine",
            "RACINE LOGIQUE",
            "RAPPORT NETTOYAGE",
            "Restaurer",
            "Sélectionner toute la catégorie",
            "TOUT DÉSÉLECTIONNER",
            "TOUT SÉLECTIONNER",
            "VIRGIL",
            "VOIR LE DERNIER RAPPORT",
            "Vider la quarantaine maintenant",
            "Voir le dernier rapport de nettoyage",
            "À REVOIR MANUELLEMENT"
        }, labels);
    }

    [Fact]
    public void Cleanup_selection_and_deletion_path_attributes_are_unchanged()
    {
        var document = Load();
        AssertAttributes(Named(document, "AnalyzeZonesButton"),
            "AutomationProperties.Name=Analyser les zones de nettoyage",
            "Command={Binding AnalyzeZonesCommand}",
            "Content=ANALYSER NETTOYAGE COMPLET",
            "IsEnabled={Binding IsAnalyzeEnabled}",
            "Name=AnalyzeZonesButton",
            "Visibility={Binding IsAnalyzeVisible, Converter={StaticResource BooleanToVisibilityConverter}}");
        var again = Named(document, "AnalyzeAgainButton");
        AssertAttributes(again,
            "AutomationProperties.Name=Analyser à nouveau",
            "Command={Binding AnalyzeZonesCommand}",
            "Content=ANALYSER À NOUVEAU",
            "IsEnabled={Binding IsAnalyzeEnabled}",
            "Name=AnalyzeAgainButton",
            "Visibility={Binding HasCompletedAnalysis, Converter={StaticResource BooleanToVisibilityConverter}}");
        AssertStyle(again, "VirgilSecondaryButton");
        AssertAttributes(Named(document, "LaunchCleanupButton"),
            "AutomationProperties.Name=Lancer le nettoyage guidé",
            "Command={Binding LaunchCleanupSafeCommand}",
            "Content=NETTOYER LA SÉLECTION",
            "IsEnabled={Binding IsLaunchCleanupEnabled}",
            "Name=LaunchCleanupButton",
            "Visibility={Binding HasCompletedAnalysis, Converter={StaticResource BooleanToVisibilityConverter}}");
        AssertAttributes(Named(document, "AdvancedCleanupButton"),
            "AutomationProperties.Name=Lancer le nettoyage avancé guidé",
            "Command={Binding LaunchCleanupAdvancedCommand}",
            "Content=CONFIRMER LA SÉLECTION",
            "IsEnabled={Binding IsAdvancedCleanupEnabled}",
            "Name=AdvancedCleanupButton",
            "Visibility=Collapsed");
        AssertAttributes(Named(document, "ReviewManualButton"),
            "AutomationProperties.Name=Afficher les éléments à revoir manuellement",
            "Command={Binding ReviewManualCommand}",
            "Content=À REVOIR MANUELLEMENT",
            "IsEnabled={Binding IsReviewManualEnabled}",
            "Name=ReviewManualButton");
        AssertAttributes(Named(document, "ViewCleanupReportButton"),
            "AutomationProperties.Name=Voir le dernier rapport de nettoyage",
            "Command={Binding ViewReportCommand}",
            "Content=VOIR LE DERNIER RAPPORT",
            "IsEnabled={Binding IsReportButtonEnabled}",
            "Name=ViewCleanupReportButton");
        AssertAttributes(Named(document, "ZonesPanel"),
            "Background={DynamicResource App.BackgroundBrush}",
            "BorderThickness=0",
            "Foreground={DynamicResource App.TextPrimaryBrush}",
            "HorizontalContentAlignment=Stretch",
            "ItemContainerStyle={StaticResource CleanupRowContainer}",
            "ItemsSource={Binding Categories}",
            "Name=ZonesPanel",
            "ScrollViewer.CanContentScroll=False",
            "ScrollViewer.HorizontalScrollBarVisibility=Disabled",
            "ScrollViewer.VerticalScrollBarVisibility=Disabled",
            "VirtualizingPanel.IsVirtualizing=False",
            "VirtualizingPanel.ScrollUnit=Pixel",
            "VirtualizingPanel.VirtualizationMode=Recycling");
        AssertAttributes(Named(document, "ExecuteZoneButton"),
            "AutomationProperties.Name=Exécuter le nettoyage de cette zone",
            "Command={Binding ExecuteDecisionCommand}",
            "Content={Binding ExecuteZoneLabel}",
            "Name=ExecuteZoneButton");
        AssertAttributes(Named(document, "SkipZoneButton"),
            "AutomationProperties.Name=Passer cette zone",
            "Command={Binding SkipDecisionCommand}",
            "Content=PASSER",
            "Name=SkipZoneButton");
        AssertAttributes(Named(document, "CancelAllButton"),
            "AutomationProperties.Name=Annuler tout le nettoyage guidé",
            "Command={Binding CancelDecisionCommand}",
            "Content=ANNULER TOUT",
            "Name=CancelAllButton");
        AssertAttributes(Named(document, "CloseCleanupReportButton"),
            "AutomationProperties.Name=Fermer le rapport nettoyage",
            "Command={Binding CloseReportCommand}",
            "Content=FERMER",
            "HorizontalAlignment=Right",
            "Name=CloseCleanupReportButton");
        AssertAttributes(With(document, "Button", "Content", "TOUT SÉLECTIONNER"),
            "Command={Binding SelectAllCommand}",
            "Content=TOUT SÉLECTIONNER");
        AssertAttributes(With(document, "Button", "Content", "TOUT SÉLECTIONNER").Parent!,
            "IsEnabled={Binding IsIdle}");
        AssertAttributes(With(document, "Button", "Content", "TOUT DÉSÉLECTIONNER"),
            "Command={Binding DeselectAllCommand}",
            "Content=TOUT DÉSÉLECTIONNER");
        AssertAttributes(With(document, "Grid", "IsEnabled", "{Binding DataContext.IsIdle, RelativeSource={RelativeSource AncestorType=UserControl}}"),
            "IsEnabled={Binding DataContext.IsIdle, RelativeSource={RelativeSource AncestorType=UserControl}}");
        AssertAttributes(With(document, "CheckBox", "Content", "Sélectionner toute la catégorie"),
            "Content=Sélectionner toute la catégorie",
            "IsChecked={Binding Selection.IsSelected, Mode=TwoWay}",
            "IsEnabled={Binding Selection.CanSelectAsGroup}",
            "IsThreeState=True",
            "Visibility={Binding Selection.CanSelectAsGroup, Converter={StaticResource BooleanToVisibilityConverter}}");
        AssertAttributes(With(document, "CheckBox", "IsEnabled", "{Binding CanSelect}"),
            "IsChecked={Binding IsSelected}",
            "IsEnabled={Binding CanSelect}");
        AssertAttributes(With(document, "StackPanel", "Visibility", "{Binding RequiresCriticalConfirmation, Converter={StaticResource BooleanToVisibilityConverter}}"),
            "Visibility={Binding RequiresCriticalConfirmation, Converter={StaticResource BooleanToVisibilityConverter}}");
        AssertAttributes(With(document, "TextBox", "AutomationProperties.Name", "Confirmation du dossier personnel"),
            "AutomationProperties.Name=Confirmation du dossier personnel",
            "Text={Binding CriticalConfirmationText, UpdateSourceTrigger=PropertyChanged}");
        AssertAttributes(With(document, "Button", "Command", "{Binding RefreshQuarantineCommand}"),
            "Command={Binding RefreshQuarantineCommand}",
            "Content=Actualiser");
        AssertAttributes(With(document, "Button", "Command", "{Binding RestoreQuarantineCommand}"),
            "Command={Binding RestoreQuarantineCommand}",
            "Content=Restaurer");
        AssertAttributes(With(document, "Button", "Command", "{Binding PurgeQuarantineCommand}"),
            "Command={Binding PurgeQuarantineCommand}",
            "Content=Vider la quarantaine maintenant");
        AssertAttributes(With(document, "Button", "Command", "{Binding PurgeExpiredQuarantineCommand}"),
            "Command={Binding PurgeExpiredQuarantineCommand}",
            "Content={Binding ExpiredQuarantineLabel}",
            "Visibility={Binding HasExpiredQuarantine, Converter={StaticResource BooleanToVisibilityConverter}}");
        AssertAttributes(Assert.Single(Quarantine(document).Descendants(Wpf + "WrapPanel")),
            "IsEnabled={Binding IsIdle}");
        AssertAttributes(With(document, "ListBox", "ItemsSource", "{Binding QuarantineItems}"),
            "Background={DynamicResource App.BackgroundBrush}",
            "BorderThickness=0",
            "Foreground={DynamicResource App.TextPrimaryBrush}",
            "HorizontalContentAlignment=Stretch",
            "ItemsSource={Binding QuarantineItems}",
            "MaxHeight=240",
            "ScrollViewer.CanContentScroll=True",
            "ScrollViewer.HorizontalScrollBarVisibility=Disabled",
            "ScrollViewer.VerticalScrollBarVisibility=Auto",
            "VirtualizingPanel.IsVirtualizing=True",
            "VirtualizingPanel.ScrollUnit=Pixel",
            "VirtualizingPanel.VirtualizationMode=Recycling");
        AssertAttributes(Assert.Single(Quarantine(document).Descendants(Wpf + "CheckBox")),
            "IsChecked={Binding IsSelected}");
        var advanced = Named(document, "AdvancedCleanupButton");
        Assert.Equal(Wpf + "WrapPanel", advanced.Parent!.Name);
        Assert.Same(Named(document, "LaunchCleanupButton"), advanced.ElementsBeforeSelf().Last());
        Assert.Empty(advanced.ElementsAfterSelf());
        foreach (var name in new[] { "ReviewManualButton", "ViewCleanupReportButton" })
        {
            var button = Named(document, name);
            Assert.NotSame(advanced.Parent, button.Parent);
            AssertStyle(button, "VirgilSecondaryButton");
        }
    }

    [Fact]
    public void Cleanup_keeps_virgil_faces_and_progress_panel()
    {
        var document = Load();
        var faces = document.Descendants().Where(element => element.Name.LocalName == "VirgilCoreControl");
        Assert.Collection(faces,
            face => AssertExactAttributes(face,
                "AnimationDetailLevel=Compact",
                "AutomationProperties.Name=Mini noyau Virgil nettoyage",
                "Height=58",
                "IsHitTestVisible=False",
                "Name=CleanupMiniCore",
                "Width=58"),
            face => AssertExactAttributes(face,
                "AnimationDetailLevel=Compact",
                "AutomationProperties.Name=Mini noyau Virgil nettoyage",
                "Height=64",
                "IsHitTestVisible=False",
                "Name=ValidationCore",
                "Width=64"),
            face => AssertExactAttributes(face,
                "AnimationDetailLevel=Compact",
                "AutomationProperties.Name=Mini noyau Virgil rapport nettoyage",
                "Height=58",
                "IsHitTestVisible=False",
                "Name=ReportCore",
                "Width=58"));
        AssertExactAttributes(Assert.Single(document.Descendants(XName.Get("OperationProgressPanel", "clr-namespace:Virgil.App.Controls"))),
            "DataContext={Binding Operation}",
            "Visibility={Binding IsRunning, Converter={StaticResource BooleanToVisibilityConverter}}");
    }

    [Fact]
    [Trait("Category", "Windows")]
    public Task Rendered_categories_start_closed_and_meet_contrast() => ThemeContrastTests.OnSta(async () =>
    {
        var vm = await CleanupViewModelTests.ContrastFixture();
        var view = new CleanupView(vm);
        var window = Show(view);
        try
        {
            await Settle(window);
            Assert.Empty(Descendants<TabControl>(view));
            Assert.False(Assert.IsType<Button>(view.FindName("AnalyzeZonesButton")).IsVisible);
            var launch = Assert.IsType<Button>(view.FindName("LaunchCleanupButton"));
            Assert.True(launch.IsVisible);
            Assert.True(Assert.IsType<Button>(view.FindName("AnalyzeAgainButton")).IsVisible);
            var bar = Assert.IsType<WrapPanel>(launch.Parent);
            var primaryStyle = view.FindResource("VirgilPrimaryButton");
            Assert.Same(launch, Assert.Single(bar.Children.OfType<Button>(),
                button => button.IsVisible && ReferenceEquals(button.Style, primaryStyle)));

            var zones = Assert.IsType<ListBox>(view.FindName("ZonesPanel"));
            var categories = Descendants<Expander>(zones).Where(expander => expander.DataContext is CleanupCategoryItem).ToArray();
            Assert.Equal(vm.Categories.Count, categories.Length);
            Assert.All(categories, category => Assert.False(category.IsExpanded));
            var first = categories[0];
            var header = Assert.IsType<CleanupCategoryItem>(first.DataContext).Header;
            Assert.Equal(header, first.Header);
            first.IsExpanded = true;
            await Settle(window);
            Assert.Equal(header, first.Header);
            var details = Descendants<Expander>(first).ToArray();
            Assert.NotEmpty(details);
            Assert.All(details, expander => Assert.False(expander.IsExpanded));

            var measures = Descendants<TextBlock>(view)
                .Where(block => block.IsVisible && block.ActualWidth > 0 && block.ActualHeight > 0 &&
                    !string.IsNullOrWhiteSpace(block.Text))
                .Select(Measure).OrderBy(measure => measure.Ratio).ToArray();
            Assert.NotEmpty(measures);
            output.WriteLine($"Contraste minimum des catégories et de la vue (y compris les textes désactivés) : {measures[0].Message}");
            var failures = measures.Where(measure => measure.Ratio < 4.5).Select(measure => measure.Message).ToArray();
            Assert.True(failures.Length == 0, string.Join(Environment.NewLine, failures));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    [Trait("Category", "Windows")]
    public Task Rendered_rows_use_card_containers_and_keep_selection_path() => ThemeContrastTests.OnSta(async () =>
    {
        var vm = await CleanupViewModelTests.ContrastFixture();
        var view = new CleanupView(vm);
        var window = Show(view);
        try
        {
            var zones = Assert.IsType<ListBox>(view.FindName("ZonesPanel"));
            var category = Descendants<Expander>(zones).First(expander =>
                expander.DataContext is CleanupCategoryItem item && item.Selection.CanSelectAsGroup &&
                item.Rows.Any(row => row.CanSelect && !row.IsSelected));
            var container = Assert.IsType<ListBoxItem>(zones.ItemContainerGenerator.ContainerFromItem(category.DataContext));
            Assert.Equal(ThemeColor("App.CardBrush"), BrushColor(container.Background));
            container.IsSelected = true;
            Assert.Equal(ThemeColor("App.ListSelectedBrush"), BrushColor(container.Background));

            Assert.False(category.IsExpanded);
            Assert.DoesNotContain(Descendants<CheckBox>(category),
                box => Equals(box.Content, CategorySelection) && box.IsVisible);
            category.IsExpanded = true;
            await Settle(window);
            var group = Assert.Single(Descendants<CheckBox>(category), box => Equals(box.Content, CategorySelection));
            Assert.True(group.IsVisible);
            var details = Assert.Single(Descendants<Grid>(category), grid => grid.Children.Contains(group));
            var checkbox = Descendants<CheckBox>(details).First(box =>
                box.IsVisible && box.DataContext is CleanupSelectionRow row && row.CanSelect && !row.IsSelected);
            var selection = Assert.IsType<CleanupSelectionRow>(checkbox.DataContext);

            checkbox.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, true);
            await Settle(window);
            Assert.True(selection.IsSelected);
            checkbox.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, false);
            await Settle(window);
            Assert.False(selection.IsSelected);

            category.IsExpanded = false;
            await Settle(window);
            Assert.False(group.IsVisible);
        }
        finally
        {
            window.Close();
        }
    });

    private static XDocument Load() => XDocument.Load(Path.Combine(TestRepositoryRoot.FindRepositoryRoot(),
        "src", "Virgil.App", "Views", "CleanupView.xaml"));

    private static XElement With(XDocument document, string tag, string attribute, string value) =>
        Assert.Single(document.Descendants(Wpf + tag), element => (string?)element.Attribute(attribute) == value);

    private static XElement Named(XDocument document, string name) =>
        Assert.Single(document.Descendants(), element => (string?)element.Attribute(Xaml + "Name") == name);

    private static XElement Quarantine(XDocument document) => With(document, "Expander", "Header", "Quarantaine");

    private static void AssertStyle(XElement element, string style) =>
        Assert.Equal($"{{StaticResource {style}}}", (string?)element.Attribute("Style"));

    private static string? SetterValue(XElement element, string property) =>
        (string?)Assert.Single(element.Elements(Wpf + "Setter"),
            setter => (string?)setter.Attribute("Property") == property).Attribute("Value");

    private static void AssertBackgroundTrigger(XElement trigger, string property, string brush)
    {
        Assert.Equal(property, (string?)trigger.Attribute("Property"));
        Assert.Equal("True", (string?)trigger.Attribute("Value"));
        Assert.Equal($"{{DynamicResource {brush}}}", SetterValue(trigger, "Background"));
    }

    private static void AssertAttributes(XElement element, params string[] expected) =>
        AssertAttributeSet(element.Attributes().Where(attribute => attribute.Name.LocalName
            is not ("Style" or "Margin" or "Padding" or "Grid.Row" or "Grid.Column")), expected);

    private static void AssertExactAttributes(XElement element, params string[] expected) =>
        AssertAttributeSet(element.Attributes(), expected);

    private static void AssertAttributeSet(IEnumerable<XAttribute> attributes, string[] expected) =>
        Assert.Equal(expected.Order(StringComparer.Ordinal),
            attributes.Select(attribute => $"{(attribute.Name == Xaml + "Name" ? "Name" : attribute.Name)}={attribute.Value}")
                .Order(StringComparer.Ordinal));

    private static Color ThemeColor(string key) => BrushColor(Application.Current.FindResource(key));

    private static Color BrushColor(object brush) => Assert.IsType<SolidColorBrush>(brush).Color;

    private static Window Show(FrameworkElement view)
    {
        var window = new Window
        {
            Content = view, Width = 1280, Height = 720, ShowInTaskbar = false,
            Background = (Brush)Application.Current.FindResource("App.BackgroundBrush"),
            Foreground = (Brush)Application.Current.FindResource("App.TextPrimaryBrush"),
            FontFamily = new FontFamily("Segoe UI")
        };
        window.Show();
        view.Measure(new Size(1280, 720));
        view.Arrange(new Rect(0, 0, 1280, 720));
        window.UpdateLayout();
        return window;
    }

    private static async Task Settle(Window window)
    {
        window.UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
    }

    private static (double Ratio, string Message) Measure(TextBlock block)
    {
        var foreground = BrushColor(block.Foreground);
        var background = ThemeColor("App.BackgroundBrush");
        for (DependencyObject? node = block; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            Brush? brush = node switch
            {
                Border border => border.Background,
                Panel panel => panel.Background,
                Control control => control.Background,
                TextBlock text => text.Background,
                _ => null
            };
            if (brush is SolidColorBrush solid && solid.Color.A == 255 && solid.Opacity == 1)
            {
                background = solid.Color;
                break;
            }
        }

        var opacity = block.Foreground.Opacity * foreground.A / 255d;
        for (DependencyObject? node = block; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is UIElement element) opacity *= element.Opacity;
        byte Blend(byte fg, byte bg) => (byte)Math.Round(fg * opacity + bg * (1 - opacity));
        foreground = Color.FromRgb(Blend(foreground.R, background.R), Blend(foreground.G, background.G),
            Blend(foreground.B, background.B));
        var ratio = ContrastChecker.Ratio(foreground, background);
        return (ratio, $"« {block.Text} » : {foreground} / {background} = {ratio:F2}:1");
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
}
