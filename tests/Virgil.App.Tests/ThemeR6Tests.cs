using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using Virgil.App.ViewModels;
using Virgil.App.Views;
using Virgil.Contracts;
using Virgil.Core.Actions;
using Virgil.Core.Interventions;
using Xunit;
using Xunit.Abstractions;

namespace Virgil.Tests;

public sealed class ThemeR6Tests(ITestOutputHelper output)
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private const string Subtitle = "{StaticResource VirgilSubtitle}";
    private const string Scrim = "{DynamicResource App.OverlayScrimBrush}";

    [Fact]
    public void Repairs_keep_one_technical_details_fold_and_four_flat_sections()
    {
        var root = ReadView();
        var elements = root.Descendants().ToArray();
        Assert.DoesNotContain(elements, e => e.Name.LocalName is "ComboBox" or "TabControl" or "TabItem" or "ListBox");
        var details = Assert.Single(elements, e => e.Name.LocalName == "Expander");
        AssertAttributes(details, "x:Name=InterventionsTechnicalDetails", "Header=Détails techniques", "IsExpanded=False");

        string[] names = ["SystemActionsPanel", "NetworkActionsPanel", "StorageActionsPanel", "InterfaceActionsPanel"];
        string[] titles = ["SYSTÈME", "RÉSEAU", "STOCKAGE", "INTERFACE WINDOWS"];
        var panels = names.Select(name => Named(root, name)).ToArray();
        Assert.Equal(panels, elements.Where(e => panels.Contains(e)));
        for (var i = 0; i < panels.Length; i++)
        {
            var panel = panels[i];
            var title = By(root, "Text", titles[i]);
            Assert.Equal(Presentation + "ItemsControl", panel.Name);
            Assert.Equal("{StaticResource InterventionCardTemplate}", (string?)panel.Attribute("ItemTemplate"));
            Assert.DoesNotContain(panel.Ancestors(), e => e.Name.LocalName == "Expander");
            Assert.Same(title, panel.Parent!.ElementsBeforeSelf().Last());
        }

        Assert.DoesNotContain(elements, e => (string?)e.Attribute(Xaml + "Name") == "ReturnHomeButton");
        Assert.DoesNotContain(root.DescendantsAndSelf().Attributes(), a =>
            a.Value.Contains("ReturnHome", StringComparison.OrdinalIgnoreCase) ||
            a.Value.Contains("retour", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Repairs_use_theme_scale_and_scrims()
    {
        var root = ReadView();
        var attributes = root.DescendantsAndSelf().Attributes().Where(a => !a.IsNamespaceDeclaration).ToArray();
        var invalid = attributes.Where(a => a.Name.LocalName is "FontSize" or "FontWeight" or "FontStyle" or "FontFamily"
            || ((a.Name.LocalName is "Background" or "Foreground" or "BorderBrush" or "Fill" or "Stroke") && !a.Value.StartsWith('{')))
            .Select(a => $"{a.Parent!.Name.LocalName} ({(string?)a.Parent.Attribute(Xaml + "Name")}) : {a}");
        Assert.True(!invalid.Any(), $"Attributs hors thème : {string.Join(Environment.NewLine, invalid)}");
        Assert.Equal("{StaticResource VirgilPageTitle}", (string?)By(root, "Text", "Réparation").Attribute("Style"));
        Assert.Equal(Subtitle, (string?)By(root, "Text", "RAPPORT INTERVENTIONS").Attribute("Style"));
        AssertAttributes(Named(root, "ValidationTitleText"), "x:Name=ValidationTitleText", "Text={Binding ValidationTitle}",
            $"Style={Subtitle}", "TextWrapping=Wrap");
        foreach (var name in new[] { "InterventionValidationOverlay", "InterventionsReportOverlay" })
        {
            var overlay = Named(root, name);
            Assert.Equal(Presentation + "Grid", overlay.Name);
            Assert.Equal(Scrim, (string?)overlay.Attribute("Background"));
        }

        string[] names =
        [
            "AdvancedRepairsHint",
            "AnalyzeInterventionsButton",
            "CancelAllInterventionsButton",
            "CloseInterventionsReportButton",
            "ExecuteInterventionButton",
            "InterfaceActionsPanel",
            "InterventionValidationOverlay",
            "InterventionsMiniCore",
            "InterventionsOverallText",
            "InterventionsReportOverlay",
            "InterventionsReportText",
            "InterventionsStatusText",
            "InterventionsTechnicalDetails",
            "NetworkActionsPanel",
            "RecommendedCountText",
            "RunGuidedButton",
            "RunSelectionButton",
            "ShowAllRepairsButton",
            "SkipInterventionButton",
            "StorageActionsPanel",
            "SystemActionsPanel",
            "ValidationCommandText",
            "ValidationCore",
            "ValidationDetailsText",
            "ValidationSafetyText",
            "ValidationTitleText",
            "ViewInterventionsReportButton",
        ];
        Assert.Equal(names, attributes.Where(a => a.Name == Xaml + "Name").Select(a => a.Value).Order(StringComparer.Ordinal));

        string[] labels =
        [
            "ACTIONS RECOMMANDÉES",
            "ANNULER TOUT",
            "Analyse approfondie de l’image (DISM ScanHealth, facultatif)",
            "Analyser les interventions",
            "Annuler le parcours",
            "COMMANDE AUTORISÉE",
            "Confirmation Critique sans point de restauration",
            "Détails techniques",
            "Détails techniques de la vérification",
            "EXPLICATION",
            "Exécuter cette intervention",
            "FERMER",
            "Fermer le rapport interventions",
            "GARDE-FOUS",
            "HELPER ÉLEVÉ",
            "INTERFACE WINDOWS",
            "LANCER LA SÉLECTION",
            "Lancement uniquement après confirmation d'une action admin.",
            "Lancer le parcours guidé",
            "Mini noyau Virgil interventions",
            "Mini noyau validation intervention",
            "PASSER",
            "Passer cette intervention",
            "RAPPORT INTERVENTIONS",
            "RÉSEAU",
            "Réparation",
            "Réparations avancées (cache du Microsoft Store, vérification du disque au redémarrage, remise à zéro de Windows Update) : bouton « TOUTES LES RÉPARATIONS », puis bas des sections SYSTÈME et STOCKAGE.",
            "STOCKAGE",
            "SYSTÈME",
            "Scanner et réparer",
            "TOUTES LES RÉPARATIONS",
            "VIRGIL",
            "VOIR LE DERNIER RAPPORT",
            "Validation séparée par action. Aucune commande libre. Aucun redémarrage automatique.",
            "Voir le dernier rapport interventions",
            "Vérifier",
            "ÉTAT GLOBAL",
        ];
        Assert.Equal(labels, attributes.Where(a => (a.Name.LocalName is "Content" or "Text" or "Header" or "Title"
            or "AutomationProperties.Name") && !a.Value.StartsWith('{'))
            .Select(a => a.Value).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Category", "Windows")]
    public Task Rendered_repairs_page_has_no_back_button_and_meets_contrast() => ThemeContrastTests.OnSta(async () =>
    {
        InterventionId[] ids = [InterventionId.ResetStoreCache, InterventionId.ScheduleSystemDiskCheck, InterventionId.ResetWindowsUpdate];
        var actions = new FakeActions();
        var vm = new InterventionsViewModel(new FakeDiagnostics(ids), actions, new InterventionReportBuilder(),
            new CleanupViewModelTests.FakeHistory(), new ConfirmationService(TimeProvider.System));
        await vm.AnalyzeCommand.ExecuteAsync(null);

        var view = new InterventionsView(vm);
        var window = Show(view);
        try
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var elapsed = Stopwatch.StartNew();
            while (vm.IsBusy && elapsed.Elapsed < TimeSpan.FromSeconds(5))
                await Task.Delay(25);
            Assert.False(vm.IsBusy, "Catalogue au repos attendu après 5 s au plus. État observé : IsBusy=True.");
            window.UpdateLayout();

            Assert.DoesNotContain(Descendants<Button>(view), b => b.IsVisible && Equals(b.Content, "RETOUR ACCUEIL"));
            var blocks = Descendants<TextBlock>(view).Where(IsVisibleText).ToArray();
            Assert.Same(view.FindResource("VirgilPageTitle"), Assert.Single(blocks, b => b.Text == "Réparation").Style);
            var cards = Descendants<CheckBox>(view).Where(c => c.IsVisible && c.DataContext is InterventionItemViewModel).ToArray();
            foreach (var id in ids)
                Assert.Contains(cards, c => Equals(c.Content, id.ToString()));
            Assert.All(cards, c => Assert.False(c.IsChecked ?? true));
            var items = vm.SystemItems.Concat(vm.NetworkItems).Concat(vm.StorageItems).Concat(vm.InterfaceItems);
            Assert.All(items, i => Assert.False(i.IsSelected));

            var measures = blocks.Select(Measure).OrderBy(m => m.Ratio).ToArray();
            output.WriteLine($"Contraste minimum : {measures[0].Message}");
            var failures = measures.Where(m => m.Ratio < 4.5).Select(m => m.Message).ToArray();
            Assert.True(failures.Length == 0, string.Join(Environment.NewLine, failures));
            Assert.Equal(0, actions.Calls);
            Assert.False(vm.IsValidationOpen);
            Assert.False(vm.IsReportOpen);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Repairs_selection_validation_and_confirmation_attributes_are_unchanged()
    {
        var root = ReadView();
        var card = Assert.Single(root.Descendants(Presentation + "DataTemplate"),
            e => (string?)e.Attribute(Xaml + "Key") == "InterventionCardTemplate");
        Assert.Equal(Presentation + "UserControl", root.Name);
        AssertAttributes(root, "x:Class=Virgil.App.Views.InterventionsView", "MinWidth=0", "MinHeight=0", "KeyboardNavigation.TabNavigation=Continue", "FocusManager.IsFocusScope=True");
        AssertAttributes(Assert.Single(root.Descendants(), e => e.Name.LocalName == "OperationProgressPanel"), "Grid.Row=0", "DataContext={Binding Operation}", "CancelAutomationId=InterventionsCancelButton");
        AssertAttributes(Assert.Single(card.Descendants(Presentation + "Border")), "Style={StaticResource VirgilHudCard}", "Margin=0,0,0,8");
        AssertAttributes(Assert.Single(card.Descendants(Presentation + "CheckBox")), "Content={Binding Title}", "IsChecked={Binding IsSelected, Mode=TwoWay}", "IsEnabled={Binding IsAvailable}", "Margin=0,0,0,8", "Foreground={DynamicResource App.TextPrimaryBrush}");
        AssertAttributes(Assert.Single(card.Descendants(Presentation + "ItemsControl")), "ItemsSource={Binding Lines}");
        AssertAttributes(Assert.Single(Named(root, "InterventionsTechnicalDetails").Descendants(Presentation + "TextBox")), "Text={Binding TechnicalDetailsText, Mode=OneWay}", "IsReadOnly=True", "TextWrapping=Wrap", "MaxHeight=240", "VerticalScrollBarVisibility=Auto", "AutomationProperties.Name=Détails techniques de la vérification");
        AssertAttributes(By(root, "IsChecked", "{Binding IncludeDeepScan}"), "Content=Analyse approfondie de l’image (DISM ScanHealth, facultatif)", "IsChecked={Binding IncludeDeepScan}", "IsEnabled={Binding IsIdle}", "Margin=0,0,0,8");
        var buttons = Named(root, "AnalyzeInterventionsButton").Parent!;
        Assert.Equal(Presentation + "WrapPanel", buttons.Name);
        Assert.Equal(
            new[] { "AnalyzeInterventionsButton", "RunGuidedButton", "ShowAllRepairsButton", "RunSelectionButton", "ViewInterventionsReportButton" },
            buttons.Elements().Where(e => (string?)e.Attribute(Xaml + "Name") != "ReturnHomeButton")
                .Select(e => (string?)e.Attribute(Xaml + "Name")));
        Assert.Same(buttons, Named(root, "AdvancedRepairsHint").ElementsBeforeSelf().Last());
        AssertAttributes(buttons, "KeyboardNavigation.TabNavigation=Continue");
        AssertAttributes(Named(root, "AnalyzeInterventionsButton"), "x:Name=AnalyzeInterventionsButton", "IsEnabled={Binding IsIdle}", "Content=Vérifier", "Style={StaticResource VirgilPrimaryButton}", "MinWidth=210", "Margin=0,0,8,8", "AutomationProperties.Name=Analyser les interventions", "Command={Binding VerifyHealthCommand}");
        AssertAttributes(Named(root, "RunGuidedButton"), "x:Name=RunGuidedButton", "IsEnabled={Binding IsIdle}", "Content=Scanner et réparer", "Style={StaticResource VirgilPrimaryButton}", "MinWidth=205", "Margin=0,0,8,8", "AutomationProperties.Name=Lancer le parcours guidé", "Command={Binding ScanRepairCommand}");
        AssertAttributes(Named(root, "ShowAllRepairsButton"), "x:Name=ShowAllRepairsButton", "Content=TOUTES LES RÉPARATIONS", "Command={Binding AnalyzeCommand}", "IsEnabled={Binding IsIdle}", "Style={StaticResource VirgilSecondaryButton}", "Margin=0,0,8,8");
        AssertAttributes(Named(root, "RunSelectionButton"), "x:Name=RunSelectionButton", "Content=LANCER LA SÉLECTION", "Command={Binding RunGuidedCommand}", "IsEnabled={Binding IsRunSelectionEnabled}", "Style={StaticResource VirgilPrimaryButton}", "Margin=0,0,8,8");
        AssertAttributes(Named(root, "ViewInterventionsReportButton"), "x:Name=ViewInterventionsReportButton", "IsEnabled={Binding IsReportButtonEnabled}", "Content=VOIR LE DERNIER RAPPORT", "Style={StaticResource VirgilSecondaryButton}", "MinWidth=190", "Margin=0,0,8,8", "AutomationProperties.Name=Voir le dernier rapport interventions", "Command={Binding ViewReportCommand}");
        AssertAttributes(Named(root, "AdvancedRepairsHint"), "x:Name=AdvancedRepairsHint", "Style={StaticResource VirgilHudSecondaryText}", "TextWrapping=Wrap", "Text=Réparations avancées (cache du Microsoft Store, vérification du disque au redémarrage, remise à zéro de Windows Update) : bouton « TOUTES LES RÉPARATIONS », puis bas des sections SYSTÈME et STOCKAGE.");
        AssertAttributes(Named(root, "InterventionsOverallText"), "x:Name=InterventionsOverallText", "Text={Binding OverallText}", "Style={StaticResource VirgilHudSecondaryText}", "Margin=0,4,0,10");
        AssertAttributes(Named(root, "RecommendedCountText"), "x:Name=RecommendedCountText", "Text={Binding RecommendedCountText}", "Style={StaticResource VirgilHudSecondaryText}", "Margin=0,4,0,0");
        AssertAttributes(Named(root, "SystemActionsPanel"), "x:Name=SystemActionsPanel", "ItemsSource={Binding SystemItems}", "ItemTemplate={StaticResource InterventionCardTemplate}", "KeyboardNavigation.TabNavigation=Continue");
        AssertAttributes(Named(root, "NetworkActionsPanel"), "x:Name=NetworkActionsPanel", "ItemsSource={Binding NetworkItems}", "ItemTemplate={StaticResource InterventionCardTemplate}", "KeyboardNavigation.TabNavigation=Continue");
        AssertAttributes(Named(root, "StorageActionsPanel"), "x:Name=StorageActionsPanel", "ItemsSource={Binding StorageItems}", "ItemTemplate={StaticResource InterventionCardTemplate}", "KeyboardNavigation.TabNavigation=Continue");
        AssertAttributes(Named(root, "InterfaceActionsPanel"), "x:Name=InterfaceActionsPanel", "ItemsSource={Binding InterfaceItems}", "ItemTemplate={StaticResource InterventionCardTemplate}", "KeyboardNavigation.TabNavigation=Continue");
        AssertAttributes(Named(root, "InterventionValidationOverlay"), true, "Grid.Row=1", "x:Name=InterventionValidationOverlay", "Panel.ZIndex=20", "Visibility={Binding IsValidationOpen, Converter={StaticResource BoolToVisibility}}", "FocusManager.IsFocusScope=True", "KeyboardNavigation.TabNavigation=Cycle");
        AssertAttributes(Named(root, "InterventionsReportOverlay"), true, "Grid.Row=1", "x:Name=InterventionsReportOverlay", "Panel.ZIndex=30", "Visibility={Binding IsReportOpen, Converter={StaticResource BoolToVisibility}}", "FocusManager.IsFocusScope=True", "KeyboardNavigation.TabNavigation=Cycle");
        AssertAttributes(Named(root, "ValidationDetailsText"), "x:Name=ValidationDetailsText", "Text={Binding ValidationDetails}", "Style={StaticResource VirgilHudSecondaryText}", "TextWrapping=Wrap", "Margin=0,4,0,12");
        AssertAttributes(Named(root, "ValidationCommandText"), "x:Name=ValidationCommandText", "Text={Binding ValidationCommand}", "Style={StaticResource VirgilHudSecondaryText}", "TextWrapping=Wrap", "Margin=0,4,0,12");
        AssertAttributes(Named(root, "ValidationSafetyText"), "x:Name=ValidationSafetyText", "Text={Binding ValidationSafety}", "Style={StaticResource VirgilHudSecondaryText}", "TextWrapping=Wrap");
        AssertAttributes(By(root, "Text", "{Binding CriticalConfirmationPrompt}"), "Text={Binding CriticalConfirmationPrompt}", "TextWrapping=Wrap", "Style={StaticResource VirgilHudSecondaryText}");
        var typed = By(root, "Text", "{Binding TypedConfirmation, UpdateSourceTrigger=PropertyChanged}");
        Assert.Equal(Presentation + "TextBox", typed.Name);
        AssertAttributes(typed, "Text={Binding TypedConfirmation, UpdateSourceTrigger=PropertyChanged}", "AutomationProperties.Name=Confirmation Critique sans point de restauration");
        var execute = Named(root, "ExecuteInterventionButton");
        var decisions = execute.Parent!;
        Assert.Equal(Presentation + "StackPanel", decisions.Name);
        Assert.Equal(new[] { execute, Named(root, "SkipInterventionButton"), Named(root, "CancelAllInterventionsButton") },
            decisions.Elements());
        AssertAttributes(decisions, "Grid.Row=2", "Grid.ColumnSpan=2", "Orientation=Horizontal", "HorizontalAlignment=Right", "KeyboardNavigation.TabNavigation=Continue");
        AssertAttributes(Named(root, "ExecuteInterventionButton"), "x:Name=ExecuteInterventionButton", "Content={Binding ExecuteActionLabel}", "Style={StaticResource VirgilPrimaryButton}", "AutomationProperties.Name=Exécuter cette intervention", "Command={Binding ExecuteDecisionCommand}");
        AssertAttributes(Named(root, "SkipInterventionButton"), "x:Name=SkipInterventionButton", "Content=PASSER", "Style={StaticResource VirgilSecondaryButton}", "Margin=10,0,0,0", "AutomationProperties.Name=Passer cette intervention", "Command={Binding SkipDecisionCommand}");
        AssertAttributes(Named(root, "CancelAllInterventionsButton"), "x:Name=CancelAllInterventionsButton", "Content=ANNULER TOUT", "Style={StaticResource VirgilSecondaryButton}", "Margin=10,0,0,0", "AutomationProperties.Name=Annuler le parcours", "Command={Binding CancelDecisionCommand}");
        AssertAttributes(Named(root, "InterventionsReportText"), "x:Name=InterventionsReportText", "Text={Binding ReportText}", "Style={StaticResource VirgilHudSecondaryText}", "TextWrapping=Wrap");
        AssertAttributes(Named(root, "CloseInterventionsReportButton"), "x:Name=CloseInterventionsReportButton", "Grid.Row=2", "Content=FERMER", "Style={StaticResource VirgilSecondaryButton}", "HorizontalAlignment=Right", "AutomationProperties.Name=Fermer le rapport interventions", "Command={Binding CloseReportCommand}");
        Assert.Contains(Named(root, "InterventionValidationOverlay"), execute.Ancestors());
        Assert.Contains(Named(root, "InterventionValidationOverlay"), typed.Ancestors());
        Assert.Contains(Named(root, "InterventionsReportOverlay"), Named(root, "CloseInterventionsReportButton").Ancestors());
    }

    [Fact]
    public void Repairs_keep_virgil_faces()
    {
        var root = ReadView();
        var mini = Named(root, "InterventionsMiniCore");
        var validation = Named(root, "ValidationCore");
        Assert.Equal(new[] { mini, validation }, root.Descendants().Where(e => e.Name.LocalName == "VirgilCoreControl"));
        AssertAttributes(mini, "x:Name=InterventionsMiniCore", "Width=72", "Height=72", "AnimationDetailLevel=Compact", "AutomationProperties.Name=Mini noyau Virgil interventions");
        AssertAttributes(validation, "x:Name=ValidationCore", "Width=72", "Height=72", "AnimationDetailLevel=Compact", "IsHitTestVisible=False", "AutomationProperties.Name=Mini noyau validation intervention");
        Assert.Contains(Named(root, "InterventionValidationOverlay"), validation.Ancestors());
        Assert.Equal(Presentation + "Grid", validation.Parent!.Name);
        var heading = validation.ElementsAfterSelf().First();
        Assert.Equal(Presentation + "StackPanel", heading.Name);
        var virgil = By(heading, "Text", "VIRGIL");
        Assert.Equal("{StaticResource VirgilHudSectionTitle}", (string?)virgil.Attribute("Style"));
        Assert.Equal(new[] { virgil, Named(root, "ValidationTitleText") }, heading.Elements());
        Assert.DoesNotContain(root.Descendants(Presentation + "DataTemplate"),
            e => ((string?)e.Attribute("DataType"))?.Contains("String", StringComparison.Ordinal) == true);
    }

    private static XElement ReadView() =>
        XDocument.Load(Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), "src/Virgil.App/Views/InterventionsView.xaml")).Root!;

    private static XElement By(XElement root, XName attribute, string value) =>
        Assert.Single(root.Descendants(), e => (string?)e.Attribute(attribute) == value);

    private static XElement Named(XElement root, string name) => By(root, Xaml + "Name", name);

    private static void AssertAttributes(XElement element, params string[] expected) => AssertAttributes(element, false, expected);

    private static void AssertAttributes(XElement element, bool overlay, params string[] expected)
    {
        var actual = element.Attributes().Where(a => !a.IsNamespaceDeclaration && !(overlay && a.Name == "Background"))
            .Select(a => $"{(a.Name.Namespace == Xaml ? "x:" + a.Name.LocalName : a.Name.ToString())}={a.Value}");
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

    private sealed class FakeDiagnostics(InterventionId[] ids) : IInterventionDiagnosticService
    {
        public Task<InterventionDiagnostic> DiagnoseAsync(InterventionId id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<InterventionDiagnostic>> DiagnoseAllAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<InterventionDiagnostic>>(ids.Select((id, index) => new InterventionDiagnostic
            {
                Definition = new() { Id = id, Title = id.ToString(), DisplayOrder = index },
                IsAvailable = true,
                Status = InterventionStatus.Recommended
            }).ToArray());
    }

    private sealed class FakeActions : IInterventionExecutionService
    {
        public int Calls { get; private set; }

        public Task<InterventionExecutionResult> ExecuteAsync(InterventionDiagnostic diagnostic, ConfirmedPlan? plan, CancellationToken cancellationToken)
        {
            Calls++;
            throw new InvalidOperationException("Aucune exécution attendue.");
        }

        public InterventionExecutionResult Skip(InterventionDiagnostic diagnostic) => throw new NotSupportedException();
        public InterventionExecutionResult Cancel(InterventionDiagnostic diagnostic) => throw new NotSupportedException();
        public InterventionSessionReport CreateReport(DateTimeOffset startedAt, IReadOnlyList<InterventionDiagnostic> proposedActions,
            IReadOnlyList<InterventionExecutionResult> results, IReadOnlyList<string> errors) => throw new NotSupportedException();
    }
}
