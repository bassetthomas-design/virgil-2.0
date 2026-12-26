using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using Virgil.App.Services;
using Virgil.App.ViewModels;
using Virgil.App.Views;
using Virgil.Contracts;
using Virgil.Core.Reports;
using Xunit;
using Xunit.Abstractions;

namespace Virgil.Tests;

public sealed class ThemeR9Tests(ITestOutputHelper output)
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const string Subtitle = "{StaticResource VirgilSubtitle}";
    private const string BodyStrong = "{StaticResource VirgilBodyStrong}";
    private const string ReportsTitle = "RAPPORTS / HISTORIQUE";

    [Fact]
    public void Reports_header_keeps_three_page_actions_without_return_home()
    {
        var root = LoadView();
        Assert.Equal("{StaticResource VirgilPageTitle}", (string?)WithAttribute(root, "Text", ReportsTitle).Attribute("Style"));
        var header = Assert.IsType<XElement>(Named(root, "LastPersistentReportButton").Parent);
        Assert.Equal("WrapPanel", header.Name.LocalName);
        Assert.Equal(new[] { "LastPersistentReportButton", "RefreshHistoryButton", "ExportSelectedReportButton" },
            header.Elements().Select(button => (string?)button.Attribute(Xaml + "Name")));
        Assert.Equal(10, Elements(root, "Button").Count());
        Assert.DoesNotContain(root.DescendantsAndSelf().Attributes(), attribute =>
            attribute.Value.Contains("ReturnHome", StringComparison.OrdinalIgnoreCase) ||
            attribute.Value.Contains("retour", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(root.Descendants(), element => element.Name.LocalName is "Expander" or "ComboBox" or "TabControl");
    }

    [Fact]
    public void Reports_use_theme_scale_and_scrim()
    {
        var root = LoadView();
        var faults = root.DescendantsAndSelf().Attributes().Where(attribute => attribute.Name.LocalName switch
        {
            "FontSize" or "FontWeight" or "FontStyle" or "FontFamily" => true,
            "Background" or "Foreground" or "BorderBrush" or "Fill" or "Stroke" => !attribute.Value.StartsWith('{'),
            _ => false
        }).Select(attribute => $"{attribute.Parent?.Name.LocalName} {attribute.Name}=\"{attribute.Value}\"").ToArray();
        Assert.True(faults.Length == 0, string.Join("\n", faults));

        var template = Assert.Single(Elements(Named(root, "HistoryPanel"), "DataTemplate"));
        var header = WithAttribute(template, "Text", "{Binding Header}");
        Assert.Equal("TextBlock", header.Name.LocalName);
        AssertAttributes(header, "Text={Binding Header}", $"Style={BodyStrong}", "TextWrapping=Wrap", "Margin=0,3,0,0");
        var detailsTitle = Named(root, "DetailsTitleText");
        Assert.Equal("TextBlock", detailsTitle.Name.LocalName);
        AssertAttributes(detailsTitle, "x:Name=DetailsTitleText", "Text={Binding DetailsTitle}", $"Style={Subtitle}");
        Assert.Equal("{DynamicResource App.OverlayScrimBrush}", (string?)Named(root, "ReportDetailsOverlay").Attribute("Background"));

        string[] names =
        [
            "CloseReportDetailsButton",
            "DetailsTitleText",
            "ErrorsText",
            "ExecutedActionsText",
            "ExportSelectedReportButton",
            "HistoryCountText",
            "HistoryHeading",
            "HistoryPanel",
            "HistoryScrollViewer",
            "LastPersistentReportButton",
            "LatestReportSummaryText",
            "ProposedActionsText",
            "RefreshHistoryButton",
            "ReportDetailsOverlay",
            "ReportsMiniCore",
            "ReportsStatusText",
            "SaveTransientReportButton",
            "SimpleDetailsText",
            "SkippedActionsText",
            "TechnicalDetailsPanel",
            "TechnicalDetailsText",
            "ToggleTechnicalDetailsButton",
        ];
        Assert.Equal(names, root.DescendantsAndSelf().Attributes(Xaml + "Name").Select(attribute => attribute.Value).Order(StringComparer.Ordinal));

        string[] labels =
        [
            "ACTIONS EXÉCUTÉES",
            "ACTIONS PASSÉES",
            "ACTIONS PROPOSÉES",
            "Actualiser l historique local",
            "Afficher ou masquer les détails techniques",
            "COMPARAISON DE DEUX RAPPORTS",
            "COMPARER",
            "CONFIDENTIALITÉ",
            "Comparer deux rapports : cliquez sur COMPARER sur un premier rapport, puis sur un second. Lecture seule.",
            "DERNIER RAPPORT",
            "DÉTAILS TECHNIQUES",
            "ENREGISTRER DANS L HISTORIQUE",
            "ERREURS",
            "EXPORTER",
            "EXPORTER RAPPORT",
            "Enregistrer le rapport mémoire dans l historique local",
            "Exporter manuellement ce rapport",
            "Exporter manuellement le rapport sélectionné",
            "FERMER",
            "Fermer le rapport",
            "HISTORIQUE",
            "HISTORIQUE LOCAL - 30 ÉVÉNEMENTS MAXIMUM",
            "Mini noyau Virgil rapports",
            "OUVRIR",
            "Ouvrir le dernier rapport local",
            "RAPPORTS / HISTORIQUE",
            "Stockage local uniquement. Aucun envoi en ligne, aucune télémétrie, aucun export automatique.",
            "VUE SIMPLE",
        ];
        var actualLabels = root.DescendantsAndSelf().Attributes()
            .Where(attribute => attribute.Name.LocalName is "Content" or "Text" or "Header" or "Title" or "AutomationProperties.Name")
            .Select(attribute => attribute.Value.ReplaceLineEndings("\n")).Where(value => !value.StartsWith('{')).ToArray();
        Assert.Equal(labels.Select(label => label.ReplaceLineEndings("\n")), actualLabels.Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(2, actualLabels.Count(label => label == "DERNIER RAPPORT"));
    }

    [Fact]
    public void Reports_open_export_and_save_attributes_are_unchanged()
    {
        var root = LoadView();
        var header = Assert.IsType<XElement>(Named(root, "LastPersistentReportButton").Parent);
        Assert.Equal("WrapPanel", header.Name.LocalName);

        Assert.All(header.Elements(), button => Assert.Equal("Button", button.Name.LocalName));

        var historyScroll = Named(root, "HistoryScrollViewer");
        var historyStack = Assert.Single(historyScroll.Elements());
        Assert.Equal("StackPanel", historyStack.Name.LocalName);
        Assert.Same(historyStack, Named(root, "HistoryHeading").Parent);
        var latestCard = Assert.IsType<XElement>(Named(root, "LatestReportSummaryText").Parent);
        Assert.Equal("Border", latestCard.Name.LocalName);

        var template = Assert.Single(Elements(Named(root, "HistoryPanel"), "DataTemplate"));
        var card = Assert.Single(template.Elements());
        Assert.Equal("Border", card.Name.LocalName);
        var cardActions = Assert.Single(Elements(card, "WrapPanel"));
        Assert.Equal(new[] { "OUVRIR", "EXPORTER", "COMPARER" }, cardActions.Elements().Select(button => (string?)button.Attribute("Content")));
        Assert.All(cardActions.Elements(), button => Assert.Equal("Button", button.Name.LocalName));

        var notice = Assert.IsType<XElement>(WithAttribute(root, "Text", "{Binding HistoryNotice}").Parent);
        Assert.Equal("Border", notice.Name.LocalName);
        var privacy = Assert.Single(Elements(root, "Border"), border => Elements(border, "TextBlock")
            .Any(text => (string?)text.Attribute("Text") == "CONFIDENTIALITÉ"));
        Assert.Equal(3, Elements(privacy, "TextBlock").Count());

        var overlay = Named(root, "ReportDetailsOverlay");
        var detailsCard = Assert.Single(overlay.Elements());
        Assert.Equal("Border", detailsCard.Name.LocalName);
        var detailsActions = Assert.Single(Elements(detailsCard, "WrapPanel"));
        Assert.Equal(new[] { "ToggleTechnicalDetailsButton", "SaveTransientReportButton", "EXPORTER", "CloseReportDetailsButton" },
            detailsActions.Elements().Select(button => (string?)button.Attribute(Xaml + "Name") ?? (string?)button.Attribute("Content")));
        Assert.All(detailsActions.Elements(), button => Assert.Equal("Button", button.Name.LocalName));
        AssertAttributes(root,
            "x:Class=Virgil.App.Views.ReportsHistoryView",
            "MinWidth=0",
            "MinHeight=0",
            "KeyboardNavigation.TabNavigation=Continue",
            "FocusManager.IsFocusScope=True");
        AssertAttributes(Named(root, "HistoryScrollViewer"),
            "x:Name=HistoryScrollViewer",
            "VerticalScrollBarVisibility=Auto",
            "HorizontalScrollBarVisibility=Disabled",
            "Focusable=False");
        AssertAttributes(Named(root, "HistoryPanel"),
            "x:Name=HistoryPanel",
            "ItemsSource={Binding Items}",
            "KeyboardNavigation.TabNavigation=Continue");
        AssertAttributes(Named(root, "HistoryHeading"),
            "x:Name=HistoryHeading",
            "Text=HISTORIQUE LOCAL - 30 ÉVÉNEMENTS MAXIMUM",
            "Style={StaticResource VirgilHudSectionTitle}",
            "Margin=0,8,0,6");
        AssertAttributes(Named(root, "HistoryCountText"),
            "x:Name=HistoryCountText",
            "Text={Binding HistoryCountText}",
            "Style={StaticResource VirgilHudSecondaryText}",
            "Margin=0,0,0,8");
        AssertAttributes(Named(root, "LatestReportSummaryText"),
            "x:Name=LatestReportSummaryText",
            "Text={Binding LatestSummaryText}",
            "Style={StaticResource VirgilHudSecondaryText}",
            "TextWrapping=Wrap");
        AssertAttributes(Named(root, "SimpleDetailsText"),
            "x:Name=SimpleDetailsText",
            "Text={Binding SimpleDetails}",
            "Style={StaticResource VirgilHudSecondaryText}",
            "TextWrapping=Wrap",
            "Margin=0,4,0,14");
        AssertAttributes(Named(root, "ProposedActionsText"),
            "x:Name=ProposedActionsText",
            "Text={Binding ProposedActions}",
            "Style={StaticResource VirgilHudSecondaryText}",
            "TextWrapping=Wrap",
            "Margin=0,4,0,12");
        AssertAttributes(Named(root, "ExecutedActionsText"),
            "x:Name=ExecutedActionsText",
            "Text={Binding ExecutedActions}",
            "Style={StaticResource VirgilHudSecondaryText}",
            "TextWrapping=Wrap",
            "Margin=0,4,0,12");
        AssertAttributes(Named(root, "SkippedActionsText"),
            "x:Name=SkippedActionsText",
            "Text={Binding SkippedActions}",
            "Style={StaticResource VirgilHudSecondaryText}",
            "TextWrapping=Wrap",
            "Margin=0,4,0,12");
        AssertAttributes(Named(root, "ErrorsText"),
            "x:Name=ErrorsText",
            "Text={Binding Errors}",
            "Style={StaticResource VirgilHudSecondaryText}",
            "TextWrapping=Wrap",
            "Margin=0,4,0,12");
        AssertAttributes(Named(root, "TechnicalDetailsText"),
            "x:Name=TechnicalDetailsText",
            "Text={Binding TechnicalDetails}",
            "Style={StaticResource VirgilHudSecondaryText}",
            "TextWrapping=Wrap",
            "Margin=0,4,0,0");
        AssertAttributes(Named(root, "TechnicalDetailsPanel"),
            "x:Name=TechnicalDetailsPanel",
            "Visibility={Binding IsTechnicalDetailsVisible, Converter={StaticResource BooleanToVisibility}}");
        AssertAttributes(latestCard,
            "Style={StaticResource VirgilHudCard}",
            "Margin=0,0,0,8");
        AssertAttributes(header,
            "KeyboardNavigation.TabNavigation=Continue");
        AssertAttributes(card,
            "Style={StaticResource VirgilHudCard}",
            "Margin=0,0,0,8");
        AssertAttributes(WithAttribute(card, "Text", "{Binding Title}"),
            "Text={Binding Title}",
            "Style={StaticResource VirgilHudSecondaryText}",
            "TextWrapping=Wrap",
            "Margin=0,3,0,0");
        AssertAttributes(WithAttribute(card, "Text", "{Binding Summary}"),
            "Text={Binding Summary}",
            "Style={StaticResource VirgilHudSecondaryText}",
            "TextWrapping=Wrap",
            "Margin=0,3,0,0");
        AssertAttributes(WithAttribute(card, "Text", "{Binding StatusLine}"),
            "Text={Binding StatusLine}",
            "Style={StaticResource VirgilHudSecondaryText}",
            "TextWrapping=Wrap",
            "Margin=0,3,0,0");
        AssertAttributes(cardActions,
            "Margin=0,8,0,0");
        AssertAttributes(notice,
            "Margin=0,0,0,8");
        AssertAttributes(Assert.Single(Elements(notice, "Style")),
            "TargetType=Border",
            "BasedOn={StaticResource VirgilHudCard}");
        AssertAttributes(Assert.Single(Elements(notice, "DataTrigger")),
            "Binding={Binding HistoryNotice}",
            "Value=");
        AssertAttributes(Assert.Single(Elements(notice, "Setter")),
            "Property=Visibility",
            "Value=Collapsed");
        AssertAttributes(Assert.Single(Elements(notice, "TextBlock")),
            "Text={Binding HistoryNotice}",
            "Style={StaticResource VirgilHudSecondaryText}",
            "TextWrapping=Wrap",
            "Margin=0,3,0,0");
        AssertAttributes(privacy,
            "Style={StaticResource VirgilHudCard}",
            "Margin=0,2,0,8");
        AssertAttributes(WithAttribute(privacy, "Text", "CONFIDENTIALITÉ"),
            "Text=CONFIDENTIALITÉ",
            "Style={StaticResource VirgilMicroLabel}");
        AssertAttributes(WithAttribute(privacy, "Text", "Stockage local uniquement. Aucun envoi en ligne, aucune télémétrie, aucun export automatique."),
            "Text=Stockage local uniquement. Aucun envoi en ligne, aucune télémétrie, aucun export automatique.",
            "Style={StaticResource VirgilHudSecondaryText}",
            "TextWrapping=Wrap",
            "Margin=0,4,0,8");
        AssertAttributes(WithAttribute(privacy, "Text", "Comparer deux rapports : cliquez sur COMPARER sur un premier rapport, puis sur un second. Lecture seule."),
            "Text=Comparer deux rapports : cliquez sur COMPARER sur un premier rapport, puis sur un second. Lecture seule.",
            "Style={StaticResource VirgilHudSecondaryText}");
        AssertAttributesExceptBackground(overlay,
            "x:Name=ReportDetailsOverlay",
            "Panel.ZIndex=30",
            "Visibility={Binding IsDetailsOpen, Converter={StaticResource BooleanToVisibility}}",
            "FocusManager.IsFocusScope=True",
            "KeyboardNavigation.TabNavigation=Cycle");
        AssertAttributes(detailsCard,
            "Style={StaticResource VirgilOverlayCard}",
            "MaxWidth=900",
            "MaxHeight=780",
            "Margin=12",
            "HorizontalAlignment=Stretch",
            "VerticalAlignment=Center");
        AssertAttributes(detailsActions,
            "Grid.Row=2",
            "HorizontalAlignment=Right");
        AssertAttributes(WithAttribute(header, "Command", "{Binding OpenLatestCommand}"),
            "x:Name=LastPersistentReportButton",
            "IsEnabled={Binding HasReports}",
            "Content=DERNIER RAPPORT",
            "Style={StaticResource VirgilPrimaryButton}",
            "MinWidth=160",
            "Margin=0,0,8,8",
            "AutomationProperties.Name=Ouvrir le dernier rapport local",
            "Command={Binding OpenLatestCommand}");
        AssertAttributes(WithAttribute(header, "Command", "{Binding RefreshCommand}"),
            "x:Name=RefreshHistoryButton",
            "Content=HISTORIQUE",
            "Style={StaticResource VirgilPrimaryButton}",
            "MinWidth=135",
            "Margin=0,0,8,8",
            "AutomationProperties.Name=Actualiser l historique local",
            "Command={Binding RefreshCommand}");
        AssertAttributes(WithAttribute(header, "Command", "{Binding ExportSelectedCommand}"),
            "x:Name=ExportSelectedReportButton",
            "Content=EXPORTER RAPPORT",
            "Style={StaticResource VirgilSecondaryButton}",
            "MinWidth=165",
            "Margin=0,0,8,8",
            "IsEnabled={Binding IsExportEnabled}",
            "AutomationProperties.Name=Exporter manuellement le rapport sélectionné",
            "Command={Binding ExportSelectedCommand}");
        AssertAttributes(WithAttribute(cardActions, "Command", "{Binding OpenCommand}"),
            "Content=OUVRIR",
            "Command={Binding OpenCommand}",
            "Style={StaticResource VirgilPrimaryButton}",
            "MinWidth=100",
            "Margin=0,0,8,0");
        AssertAttributes(WithAttribute(cardActions, "Command", "{Binding ExportCommand}"),
            "Content=EXPORTER",
            "Command={Binding ExportCommand}",
            "Style={StaticResource VirgilSecondaryButton}",
            "MinWidth=100",
            "Margin=0,0,8,0");
        AssertAttributes(WithAttribute(detailsActions, "Command", "{Binding ToggleTechnicalDetailsCommand}"),
            "x:Name=ToggleTechnicalDetailsButton",
            "Content={Binding ToggleTechnicalDetailsLabel}",
            "Style={StaticResource VirgilSecondaryButton}",
            "Margin=0,0,8,0",
            "AutomationProperties.Name=Afficher ou masquer les détails techniques",
            "Command={Binding ToggleTechnicalDetailsCommand}");
        AssertAttributes(WithAttribute(detailsActions, "Command", "{Binding SaveTransientCommand}"),
            "x:Name=SaveTransientReportButton",
            "Content=ENREGISTRER DANS L HISTORIQUE",
            "Style={StaticResource VirgilSecondaryButton}",
            "Margin=0,0,8,0",
            "Visibility={Binding CanSaveTransient, Converter={StaticResource BooleanToVisibility}}",
            "AutomationProperties.Name=Enregistrer le rapport mémoire dans l historique local",
            "Command={Binding SaveTransientCommand}");
        AssertAttributes(WithAttribute(detailsActions, "Command", "{Binding ExportCurrentCommand}"),
            "Content=EXPORTER",
            "Style={StaticResource VirgilPrimaryButton}",
            "Margin=0,0,8,0",
            "AutomationProperties.Name=Exporter manuellement ce rapport",
            "Command={Binding ExportCurrentCommand}");
        AssertAttributes(WithAttribute(detailsActions, "Command", "{Binding CloseDetailsCommand}"),
            "x:Name=CloseReportDetailsButton",
            "Content=FERMER",
            "Style={StaticResource VirgilSecondaryButton}",
            "AutomationProperties.Name=Fermer le rapport",
            "Command={Binding CloseDetailsCommand}");
    }

    [Fact]
    public void Reports_keep_virgil_face()
    {
        var root = LoadView();
        var face = Assert.Single(Elements(root, "VirgilCoreControl"));
        AssertAttributes(face, "x:Name=ReportsMiniCore", "Width=72", "Height=72",
            "AnimationDetailLevel=Compact", "AutomationProperties.Name=Mini noyau Virgil rapports");
        var header = Assert.IsType<XElement>(face.Parent);
        Assert.Equal("Grid", header.Name.LocalName);
        Assert.Contains(Named(root, "ReportsStatusText"), header.Descendants());
        Assert.DoesNotContain(Elements(root, "DataTemplate"), template =>
        {
            var dataType = (string?)template.Attribute("DataType");
            return dataType?.Split(' ', ':', '}').Contains("String", StringComparer.Ordinal) == true;
        });
    }

    [Fact]
    [Trait("Category", "Windows")]
    public Task Rendered_reports_cards_use_theme_scale_and_meet_contrast() => ThemeContrastTests.OnSta(async () =>
    {
        var report = new ReportEntry
        {
            Date = new DateTimeOffset(2026, 10, 18, 12, 30, 0, TimeSpan.Zero),
            Kind = ReportKind.QuickScan,
            Severity = ReportSeverity.Success,
            Title = "Diagnostic",
            Summary = "Tout va bien",
            Status = "Terminé"
        };
        var history = new FakeHistory { LoadResult = new() { Index = new() { Reports = new[] { report }, TotalCount = 1 } } };
        var export = new FakeExport();
        var dialog = new FakeDialog();
        var vm = new ReportsHistoryViewModel(history, export, dialog);
        await vm.RefreshAsync();
        var view = new ReportsHistoryView(vm);
        var window = Show(view);
        try
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();

            Assert.DoesNotContain(Descendants<Button>(view), button => button.IsVisible && Equals(button.Content, "RETOUR ACCUEIL"));
            var blocks = Descendants<TextBlock>(view).Where(IsVisibleText).ToArray();
            var title = Assert.Single(blocks, block => block.Text == ReportsTitle);
            Assert.Same(view.FindResource("VirgilPageTitle"), title.Style);

            var item = Assert.Single(vm.Items);
            var historyPanel = Assert.IsType<ItemsControl>(view.FindName("HistoryPanel"));
            Assert.Single(historyPanel.Items);
            var header = Assert.Single(blocks, block => ReferenceEquals(block.DataContext, item) && block.Text == item.Header);
            Assert.Same(historyPanel.FindResource("VirgilBodyStrong"), header.Style);
            Assert.Equal(FontWeights.SemiBold, header.FontWeight);
            var summary = Assert.IsType<TextBlock>(view.FindName("LatestReportSummaryText"));
            Assert.Equal(vm.LatestSummaryText.ReplaceLineEndings("\n"), summary.Text.ReplaceLineEndings("\n"));

            var measurements = blocks.Select(Measure).OrderBy(measurement => measurement.Ratio).ToArray();
            output.WriteLine($"Contraste minimum Rapports (n={measurements.Length}) : {measurements[0].Message}");
            foreach (var measurement in measurements)
                Assert.True(measurement.Ratio >= 4.5, measurement.Message);

            Assert.Equal(0, export.Calls);
            Assert.Equal(default((string, string, string, string)), dialog.Arguments);
            Assert.Equal(0, history.SaveCalls);
            Assert.Equal(1, history.LoadCalls);
            Assert.False(vm.IsDetailsOpen);
        }
        finally
        {
            window.Close();
        }
    });

    private static XElement LoadView() => Assert.IsType<XElement>(XDocument.Load(Path.Combine(
        TestRepositoryRoot.FindRepositoryRoot(), "src", "Virgil.App", "Views", "ReportsHistoryView.xaml")).Root);

    private static IEnumerable<XElement> Elements(XElement parent, string name) =>
        parent.Descendants().Where(element => element.Name.LocalName == name);

    private static XElement Named(XElement root, string name) => WithAttribute(root, Xaml + "Name", name);

    private static XElement WithAttribute(XElement root, XName name, string value) =>
        Assert.Single(root.DescendantsAndSelf(), element => (string?)element.Attribute(name) == value);

    private static void AssertAttributes(XElement element, params string[] expected) =>
        AssertAttributes(element, excluded: null, expected);

    private static void AssertAttributesExceptBackground(XElement element, params string[] expected) =>
        AssertAttributes(element, "Background", expected);

    private static void AssertAttributes(XElement element, XName? excluded, string[] expected)
    {
        var actual = element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration && attribute.Name != excluded)
            .Select(attribute =>
            {
                var name = attribute.Name.Namespace == Xaml ? $"x:{attribute.Name.LocalName}" : attribute.Name.ToString();
                return $"{name}={attribute.Value.ReplaceLineEndings("\n")}";
            });
        Assert.Equal(expected.Select(value => value.ReplaceLineEndings("\n")).Order(StringComparer.Ordinal),
            actual.Order(StringComparer.Ordinal));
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

    private sealed class FakeDialog : IFileSaveDialog
    {
        public string? Path { get; set; }
        public (string, string, string, string) Arguments { get; private set; }
        public string? PickSavePath(string title, string filter, string defaultExt, string fileName)
        {
            Arguments = (title, filter, defaultExt, fileName);
            return Path;
        }
    }

    private sealed class FakeHistory : IReportHistoryService
    {
        public ReportHistoryLoadResult LoadResult { get; set; } = new();
        public ReportSaveResult SaveResult { get; set; } = new();
        public ReportEntry? SavedReport { get; private set; }
        public int LoadCalls { get; private set; }
        public int SaveCalls { get; private set; }
        public Task<ReportHistoryLoadResult> LoadAsync(CancellationToken cancellationToken) { LoadCalls++; return Task.FromResult(LoadResult); }
        public Task<ReportSaveResult> SaveAsync(ReportEntry report, CancellationToken cancellationToken) { SaveCalls++; SavedReport = report; return Task.FromResult(SaveResult); }
        public Task<ReportEntry?> GetLatestAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ReportEntry?> GetAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeExport : IReportExportService
    {
        public int Calls { get; private set; }
        public ReportEntry? Report { get; private set; }
        public string? Path { get; private set; }
        public bool Technical { get; private set; }
        public bool Overwrite { get; private set; }
        public string BuildText(ReportEntry report, bool includeTechnicalDetails) => throw new NotSupportedException();
        public Task<ReportExportResult> ExportAsync(ReportEntry report, string destinationPath, bool includeTechnicalDetails, bool overwriteConfirmed, CancellationToken cancellationToken)
        {
            Calls++; Report = report; Path = destinationPath; Technical = includeTechnicalDetails; Overwrite = overwriteConfirmed;
            return Task.FromResult(new ReportExportResult { Success = true });
        }
    }
}
