using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using Virgil.App.Views;
using Xunit;
using Xunit.Abstractions;

namespace Virgil.Tests;

public sealed class ThemeR7Tests(ITestOutputHelper output)
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const string Card = "{StaticResource VirgilHudCard}";
    private const string Subtitle = "{StaticResource VirgilSubtitle}";
    private const string SourceTemplate = "{StaticResource UpdateSourceCardTemplate}";
    private const string SingleTemplate = "{StaticResource SingleUpdateCardTemplate}";
    private const string ModuleLabel = "INSTALLER LE MODULE WINGET";

    [Fact]
    public void Updates_header_keeps_page_actions_and_context_buttons_live_in_their_cards()
    {
        var root = Load();
        var header = Named(root, "ScanUpdatesButton").Parent!;
        Assert.Equal("WrapPanel", header.Name.LocalName);
        Assert.Equal(
            new[] { "ScanUpdatesButton", "RunSelectedButton", "ViewUpdatesReportButton", "ReturnHomeButton" },
            header.Elements().Select(Name));

        var windows = Named(root, "OpenWindowsUpdateButton");
        AssertActionFollows(Named(root, "WindowsUpdateStatusText"), windows, "0,0,0,10");
        var next = windows.ElementsAfterSelf().First();
        Assert.Equal("TextBlock", next.Name.LocalName);
        Assert.Equal("PILOTES", (string?)next.Attribute("Text"));

        var drivers = Named(root, "InspectDriversButton");
        AssertActionFollows(Named(root, "DriversStatusText"), drivers, "0,8,0,0");
        Assert.Empty(drivers.ElementsAfterSelf());

        var module = ByAttribute(root, "Content", ModuleLabel);
        AssertActionFollows(Named(root, "WingetStatusText"), module, "0,8,0,0");
        Assert.Empty(module.ElementsAfterSelf());

        Assert.Equal(14, Elements(root, "Button").Count());
        Assert.DoesNotContain(root.Descendants(), e => e.Name.LocalName is "Expander" or "ComboBox" or "TabControl");
    }

    [Fact]
    public void Updates_use_theme_scale_scrims_and_source_cards()
    {
        var root = Load();
        var violations = root.DescendantsAndSelf().SelectMany(element => element.Attributes()
            .Where(attribute => attribute.Name.LocalName is "FontSize" or "FontWeight" or "FontStyle" or "FontFamily"
                || (attribute.Name.LocalName is "Background" or "Foreground" or "BorderBrush" or "Fill" or "Stroke"
                    && !attribute.Value.StartsWith('{')))
            .Select(attribute => $"{element.Name.LocalName} ({Name(element)}) {attribute.Name.LocalName} = {attribute.Value}"))
            .ToArray();
        Assert.True(violations.Length == 0, string.Join(Environment.NewLine, violations));

        Assert.Equal("{StaticResource VirgilPageTitle}", (string?)ByAttribute(root, "Text", "MISES À JOUR").Attribute("Style"));
        Assert.Equal(Subtitle, (string?)ByAttribute(root, "Text", "RAPPORT MISES À JOUR").Attribute("Style"));
        Match(Named(root, "ValidationTitleText"), """
        <TextBlock x:Name="ValidationTitleText" Text="{Binding ValidationTitle}" Style="{StaticResource VirgilSubtitle}" TextWrapping="Wrap" />
        """);
        foreach (var name in new[] { "UpdateValidationOverlay", "UpdatesReportOverlay" })
            Assert.Equal("{DynamicResource App.OverlayScrimBrush}", (string?)Named(root, name).Attribute("Background"));

        var template = ByAttribute(root, X + "Key", "UpdateSourceCardTemplate");
        Assert.Same(ByAttribute(root, X + "Key", "SingleUpdateCardTemplate"), template.ElementsBeforeSelf().Last());
        Assert.Same(ByAttribute(root, "DataType", "{x:Type vm:UpdateItemViewModel}"), template.ElementsAfterSelf().First());
        Match(template, """
        <DataTemplate x:Key="UpdateSourceCardTemplate">
            <Border Style="{StaticResource VirgilHudCard}" Margin="0,0,0,8">
                <ContentControl Content="{Binding}" ContentTemplate="{StaticResource SingleUpdateCardTemplate}" Focusable="False" />
            </Border>
        </DataTemplate>
        """, true);
        foreach (var source in new[] { "{Binding SourceCards}", "{Binding DriverSourceCards}" })
            Assert.Equal(SourceTemplate, (string?)ByAttribute(root, "ItemsSource", source).Attribute("ItemTemplate"));
        Assert.Equal(SingleTemplate, (string?)ByAttribute(root, "Content", "{Binding SingleCard}").Attribute("ContentTemplate"));

        var names = root.DescendantsAndSelf().Select(Name).OfType<string>();
        Assert.Equal(ExpectedNames, names.Order(StringComparer.Ordinal));
        var labels = root.DescendantsAndSelf().Attributes()
            .Where(a => a.Name.LocalName is "Content" or "Text" or "Header" or "Title" or "AutomationProperties.Name")
            .Select(a => a.Value).Where(value => !value.StartsWith('{'));
        Assert.Equal(ExpectedLabels, labels.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Category", "Windows")]
    public Task Rendered_updates_cards_hold_their_actions_and_meet_contrast() =>
        ThemeContrastTests.OnStaWithin(TimeSpan.FromSeconds(10), async deadline =>
        {
            var fixture = new UpdatesSequenceViewModelTests.Fixture();
            var view = new UpdatesView(fixture.Vm);
            var window = Show(view);
            try
            {
                await WpfConditionWait.CompletionAsync(fixture.Vm.ScanUpdatesCommand.ExecuteAsync(null), "scan des mises à jour", deadline);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();

                Assert.True(fixture.Vm.IsModuleInstallVisible);
                var module = Assert.Single(Descendants<Button>(view), b => b.IsVisible && Equals(b.Content, ModuleLabel));
                AssertSameCard(view, module, "WingetStatusText");
                AssertSameCard(view, (Button)view.FindName("OpenWindowsUpdateButton"), "WindowsUpdateStatusText");
                AssertSameCard(view, (Button)view.FindName("InspectDriversButton"), "DriversStatusText");

                var title = Assert.Single(Descendants<TextBlock>(view), b => b.IsVisible && b.Text == "MISES À JOUR");
                Assert.Same(view.FindResource("VirgilPageTitle"), title.Style);
                AssertSourceCards(view, fixture.Vm.SourceCards, "SourceCards");
                AssertSourceCards(view, fixture.Vm.DriverSourceCards, "DriverSourceCards");

                var blocks = Descendants<TextBlock>(view).Where(IsVisibleText).ToArray();
                Assert.NotEmpty(blocks);
                var measurements = blocks.Select(Measure).OrderBy(m => m.Ratio).ToArray();
                output.WriteLine($"Contraste minimum sur {blocks.Length} textes, désactivés compris — {measurements[0].Message}");
                var failures = measurements.Where(m => m.Ratio < 4.5).Select(m => m.Message).ToArray();
                Assert.True(failures.Length == 0, string.Join(Environment.NewLine, failures));

                Assert.Empty(fixture.Backend.Executed);
                Assert.False(fixture.Vm.IsValidationOpen);
                Assert.False(fixture.Vm.IsReportOpen);
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    public void Updates_buttons_bindings_and_sequence_preview_are_unchanged()
    {
        var root = Load();
        var validation = Named(root, "UpdateValidationOverlay");
        var report = Named(root, "UpdatesReportOverlay");
        var progress = Elements(root, "OperationProgressPanel").Single();
        var actions = Named(root, "ExecuteUpdateButton").Parent!;
        var singleCard = ByAttribute(root, X + "Key", "SingleUpdateCardTemplate");
        var choices = ByAttribute(root, "ItemsSource", "{Binding SequenceChoices}");
        Match(root, """
        <UserControl x:Class="Virgil.App.Views.UpdatesView" MinWidth="0" MinHeight="0" KeyboardNavigation.TabNavigation="Continue" FocusManager.IsFocusScope="True" />
        """, false);
        Match(progress.Parent!, """
        <ScrollViewer Grid.Row="0" MaxHeight="220" VerticalScrollBarVisibility="Auto" Focusable="False" ClipToBounds="True" />
        """, false);
        Match(progress, """
        <controls:OperationProgressPanel DataContext="{Binding Operation}" CancelAutomationId="UpdatesCancelButton" />
        """, false);
        Match(Named(root, "ScanUpdatesButton").Parent!, """
        <WrapPanel KeyboardNavigation.TabNavigation="Continue" />
        """, false);
        Match(singleCard, """
        <DataTemplate x:Key="SingleUpdateCardTemplate">
            <StackPanel Margin="0,6,0,6">
                <TextBlock Text="{Binding Title}" Style="{StaticResource VirgilHudSecondaryText}" TextWrapping="Wrap" />
                <TextBlock Text="{Binding Status}" Style="{StaticResource VirgilHudSecondaryText}" TextWrapping="Wrap" />
                <TextBlock Text="{Binding Detail}" Style="{StaticResource VirgilHudSecondaryText}" TextWrapping="Wrap" />
                <TextBlock Text="{Binding MethodText}" Style="{StaticResource VirgilHudSecondaryText}" TextWrapping="Wrap" Visibility="{Binding HasUpdateAction, Converter={StaticResource BoolVisibility}}" />
                <Button Content="{Binding ButtonText}" IsEnabled="{Binding CanUpdate}" Visibility="{Binding HasUpdateAction, Converter={StaticResource BoolVisibility}}" Command="{Binding DataContext.RunSingleCommand, RelativeSource={RelativeSource AncestorType=UserControl}}" CommandParameter="{Binding Step}" Style="{StaticResource VirgilSecondaryButton}" HorizontalAlignment="Left" Margin="0,6,0,0" />
                <Button Content="Ouvrir le Microsoft Store" IsEnabled="{Binding CanOpenStore}" Visibility="{Binding HasStoreAction, Converter={StaticResource BoolVisibility}}" Command="{Binding DataContext.OpenStoreCommand, RelativeSource={RelativeSource AncestorType=UserControl}}" Style="{StaticResource VirgilSecondaryButton}" HorizontalAlignment="Left" Margin="0,6,0,0" />
                <Button Content="Ouvrir Steam" IsEnabled="{Binding CanOpenSteam}" Visibility="{Binding HasSteamAction, Converter={StaticResource BoolVisibility}}" Command="{Binding DataContext.OpenSteamCommand, RelativeSource={RelativeSource AncestorType=UserControl}}" Style="{StaticResource VirgilSecondaryButton}" HorizontalAlignment="Left" Margin="0,6,0,0" />
            </StackPanel>
        </DataTemplate>
        """, true);
        Match(Named(root, "ScanUpdatesButton"), """
        <Button x:Name="ScanUpdatesButton" IsEnabled="{Binding IsIdle}" Content="SCANNER LES MISES À JOUR" Style="{StaticResource VirgilPrimaryButton}" MinWidth="190" Margin="0,0,8,8" AutomationProperties.Name="Scanner les mises à jour" Command="{Binding ScanUpdatesCommand}" />
        """, false);
        Match(Named(root, "RunSelectedButton"), """
        <Button x:Name="RunSelectedButton" IsEnabled="{Binding IsRunAllEnabled}" Content="TOUT METTRE À JOUR" Style="{StaticResource VirgilPrimaryButton}" MinWidth="170" Margin="0,0,8,8" AutomationProperties.Name="Tout mettre à jour" Command="{Binding RunAllCommand}" />
        """, false);
        Match(Named(root, "OpenWindowsUpdateButton"), """
        <Button x:Name="OpenWindowsUpdateButton" IsEnabled="{Binding IsIdle}" Content="OUVRIR WINDOWS UPDATE" Style="{StaticResource VirgilSecondaryButton}" MinWidth="175" AutomationProperties.Name="Ouvrir Windows Update" Command="{Binding OpenWindowsUpdateCommand}" />
        """, false, "Margin", "HorizontalAlignment");
        Match(Named(root, "InspectDriversButton"), """
        <Button x:Name="InspectDriversButton" IsEnabled="{Binding IsIdle}" Content="EXAMINER LES PILOTES" Style="{StaticResource VirgilSecondaryButton}" MinWidth="165" AutomationProperties.Name="Examiner les pilotes" Command="{Binding InspectDriversCommand}" />
        """, false, "Margin", "HorizontalAlignment");
        Match(Named(root, "ViewUpdatesReportButton"), """
        <Button x:Name="ViewUpdatesReportButton" IsEnabled="{Binding IsReportButtonEnabled}" Content="VOIR LE RAPPORT" Style="{StaticResource VirgilSecondaryButton}" MinWidth="145" Margin="0,0,8,8" AutomationProperties.Name="Voir le rapport mises à jour" Command="{Binding ViewReportCommand}" />
        """, false);
        Match(Named(root, "ReturnHomeButton"), """
        <Button x:Name="ReturnHomeButton" IsEnabled="{Binding IsReturnHomeEnabled}" Content="RETOUR" Style="{StaticResource VirgilSecondaryButton}" MinWidth="100" Margin="0,0,8,8" AutomationProperties.Name="Retour accueil" Command="{Binding ReturnHomeCommand}" />
        """, false);
        Match(ByAttribute(root, "Content", ModuleLabel), """
        <Button Content="INSTALLER LE MODULE WINGET" Command="{Binding InstallWingetModuleCommand}" IsEnabled="{Binding IsIdle}" Visibility="{Binding IsModuleInstallVisible, Converter={StaticResource BoolVisibility}}" Style="{StaticResource VirgilSecondaryButton}" />
        """, false, "Margin", "HorizontalAlignment");
        Match(Named(root, "ExecuteUpdateButton"), """
        <Button x:Name="ExecuteUpdateButton" Content="{Binding ExecuteLabel}" Style="{StaticResource VirgilPrimaryButton}" AutomationProperties.Name="Valider cette mise à jour" Command="{Binding ExecuteDecisionCommand}" />
        """, false);
        Match(Named(root, "SkipUpdateButton"), """
        <Button x:Name="SkipUpdateButton" Content="{Binding SkipLabel}" Style="{StaticResource VirgilSecondaryButton}" Margin="10,0,0,0" AutomationProperties.Name="Passer cette mise à jour" Command="{Binding SkipDecisionCommand}" />
        """, false);
        Match(Named(root, "CancelSequenceButton"), """
        <Button x:Name="CancelSequenceButton" Content="TOUT ANNULER" Style="{StaticResource VirgilSecondaryButton}" Margin="10,0,0,0" AutomationProperties.Name="Annuler la séquence" Command="{Binding CancelDecisionCommand}" Visibility="{Binding IsCancelSequenceVisible, Converter={StaticResource BoolVisibility}}" />
        """, false);
        Match(Named(root, "CloseUpdatesReportButton"), """
        <Button x:Name="CloseUpdatesReportButton" Grid.Row="2" Content="FERMER" Style="{StaticResource VirgilSecondaryButton}" HorizontalAlignment="Right" AutomationProperties.Name="Fermer le rapport mises à jour" Command="{Binding CloseReportCommand}" />
        """, false);
        Match(Elements(ByAttribute(root, "DataType", "{x:Type vm:UpdateItemViewModel}"), "CheckBox").Single(), """
        <CheckBox Content="{Binding Header}" IsChecked="{Binding IsSelected, Mode=TwoWay}" IsEnabled="{Binding IsSelectable}" Margin="0,0,0,8" Foreground="{DynamicResource App.TextPrimaryBrush}" />
        """, false);
        Match(ByAttribute(root, "Content", "{Binding SingleCard}"), """
        <ContentControl Content="{Binding SingleCard}" ContentTemplate="{StaticResource SingleUpdateCardTemplate}" />
        """, false);
        Match(Named(root, "UpdatesListPanel"), """
        <ItemsControl x:Name="UpdatesListPanel" ItemsSource="{Binding Entries}" KeyboardNavigation.TabNavigation="Continue" />
        """, false);
        Match(Named(root, "DriversListPanel"), """
        <ItemsControl x:Name="DriversListPanel" ItemsSource="{Binding DriverCards}" ItemTemplate="{StaticResource UpdatesTextCardTemplate}" KeyboardNavigation.TabNavigation="Continue" />
        """, false);
        Match(Named(root, "ValidationDetailsText"), """
        <TextBlock x:Name="ValidationDetailsText" Text="{Binding ValidationDetails}" Style="{StaticResource VirgilHudSecondaryText}" TextWrapping="Wrap" Margin="0,4,0,12" />
        """, false);
        Match(Named(root, "ValidationCommandText"), """
        <TextBlock x:Name="ValidationCommandText" Text="{Binding ValidationCommand}" Style="{StaticResource VirgilHudSecondaryText}" TextWrapping="Wrap" Margin="0,4,0,12" />
        """, false);
        Match(Named(root, "ValidationSafetyText"), """
        <TextBlock x:Name="ValidationSafetyText" Text="{Binding ValidationSafety}" Style="{StaticResource VirgilHudSecondaryText}" TextWrapping="Wrap" />
        """, false);
        Match(Named(root, "UpdatesReportText"), """
        <TextBlock x:Name="UpdatesReportText" Text="{Binding ReportText}" Style="{StaticResource VirgilHudSecondaryText}" TextWrapping="Wrap" />
        """, false);
        Match(validation, """
        <Grid Grid.Row="1" x:Name="UpdateValidationOverlay" Panel.ZIndex="20" FocusManager.IsFocusScope="True" KeyboardNavigation.TabNavigation="Cycle" Visibility="{Binding IsValidationOpen, Converter={StaticResource BoolVisibility}}" />
        """, false, "Background");
        Match(report, """
        <Grid Grid.Row="1" x:Name="UpdatesReportOverlay" Panel.ZIndex="30" FocusManager.IsFocusScope="True" KeyboardNavigation.TabNavigation="Cycle" Visibility="{Binding IsReportOpen, Converter={StaticResource BoolVisibility}}" />
        """, false, "Background");
        Match(Elements(validation, "ScrollViewer").Single(), """
        <ScrollViewer Grid.Row="1" Grid.ColumnSpan="2" Margin="0,18,0,18" VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Disabled" Focusable="False" />
        """, false);
        Match(choices, """
        <ItemsControl ItemsSource="{Binding SequenceChoices}" Visibility="{Binding IsSequencePreview, Converter={StaticResource BoolVisibility}}" Margin="0,0,0,12">
            <ItemsControl.ItemTemplate>
                <DataTemplate>
                    <StackPanel>
                        <CheckBox AutomationProperties.AutomationId="{Binding AutomationId}" Content="{Binding Title}" IsChecked="{Binding IsSelected, Mode=TwoWay}" IsEnabled="{Binding CanSelect}" Visibility="{Binding IsSelectionVisible, Converter={StaticResource BoolVisibility}}" Foreground="{DynamicResource App.TextPrimaryBrush}" Margin="0,5,0,5" />
                        <StackPanel Visibility="{Binding HasStatus, Converter={StaticResource BoolVisibility}}" Margin="0,5,0,5">
                            <TextBlock Text="{Binding Title}" Foreground="{DynamicResource App.TextPrimaryBrush}" TextWrapping="Wrap" />
                            <TextBlock Text="{Binding Status}" Visibility="{Binding HasStatus, Converter={StaticResource BoolVisibility}}" Style="{StaticResource VirgilHudSecondaryText}" TextWrapping="Wrap" />
                        </StackPanel>
                        <TextBlock Text="{Binding HelpText}" Visibility="{Binding HasHelp, Converter={StaticResource BoolVisibility}}" Style="{StaticResource VirgilHudSecondaryText}" TextWrapping="Wrap" Margin="20,0,0,5" />
                    </StackPanel>
                </DataTemplate>
            </ItemsControl.ItemTemplate>
        </ItemsControl>
        """, true);
        Match(actions, """
        <StackPanel Grid.Row="2" Grid.ColumnSpan="2" Orientation="Horizontal" HorizontalAlignment="Right" KeyboardNavigation.TabNavigation="Continue" />
        """, false);
        Assert.Equal(new[] { "ExecuteUpdateButton", "SkipUpdateButton", "CancelSequenceButton" },
            actions.Elements().Select(Name));
        Assert.Contains(validation, Named(root, "ExecuteUpdateButton").Ancestors());
        Assert.Contains(validation, Named(root, "SkipUpdateButton").Ancestors());
        Assert.Contains(report, Named(root, "CloseUpdatesReportButton").Ancestors());
    }

    [Fact]
    public void Updates_keep_virgil_faces_and_text_card_templates()
    {
        var root = Load();
        Assert.Collection(Elements(root, "VirgilCoreControl"),
            face => Match(face, """
                <controls:VirgilCoreControl x:Name="UpdatesMiniCore" Width="72" Height="72" AnimationDetailLevel="Compact" AutomationProperties.Name="Mini noyau Virgil mises à jour" />
                """),
            face => Match(face, """
                <controls:VirgilCoreControl x:Name="ValidationCore" Width="72" Height="72" AnimationDetailLevel="Compact" IsHitTestVisible="False" AutomationProperties.Name="Mini noyau validation mise à jour" />
                """));
        Assert.Contains(Named(root, "UpdateValidationOverlay"), Named(root, "ValidationCore").Ancestors());
        Match(ByAttribute(root, "DataType", "{x:Type vm:UpdateTextCardViewModel}"), """
        <DataTemplate DataType="{x:Type vm:UpdateTextCardViewModel}">
            <Border Style="{StaticResource VirgilHudCard}" Margin="0,0,0,8">
                <TextBlock Text="{Binding Text}" Style="{StaticResource VirgilHudSecondaryText}" TextWrapping="Wrap" Margin="0,3,0,0" />
            </Border>
        </DataTemplate>
        """, true);
        Match(ByAttribute(root, X + "Key", "UpdatesTextCardTemplate"), """
        <DataTemplate x:Key="UpdatesTextCardTemplate">
            <Border Style="{StaticResource VirgilHudCard}" Margin="0,0,0,8">
                <TextBlock Text="{Binding}" Style="{StaticResource VirgilHudSecondaryText}" TextWrapping="Wrap" Margin="0,3,0,0" />
            </Border>
        </DataTemplate>
        """, true);
        Assert.DoesNotContain(Elements(root, "DataTemplate"), e =>
            ((string?)e.Attribute("DataType"))?.Contains("String", StringComparison.Ordinal) == true);
    }

    private static void AssertActionFollows(XElement status, XElement action, string margin)
    {
        Assert.Equal("Button", action.Name.LocalName);
        Assert.Equal(margin, (string?)action.Attribute("Margin"));
        Assert.Equal("Left", (string?)action.Attribute("HorizontalAlignment"));
        var stack = status.Parent!;
        Assert.Same(stack, action.Parent);
        Assert.Equal("StackPanel", stack.Name.LocalName);
        Assert.Same(action, status.ElementsAfterSelf().First());
        var border = stack.Parent!;
        Assert.Equal("Border", border.Name.LocalName);
        Assert.Equal(Card, (string?)border.Attribute("Style"));
    }

    private static void AssertSameCard(UpdatesView view, Button button, string statusName)
    {
        var card = Assert.IsType<Border>(FindCard((TextBlock)view.FindName(statusName), view));
        Assert.Same(card, FindCard(button, view));
    }

    private static Border? FindCard(DependencyObject child, UpdatesView view)
    {
        var style = view.FindResource("VirgilHudCard");
        for (var parent = VisualTreeHelper.GetParent(child); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is Border border && ReferenceEquals(style, border.Style))
                return border;
        }

        return null;
    }

    private void AssertSourceCards(UpdatesView view, System.Collections.IEnumerable cards, string source)
    {
        var items = Assert.Single(Descendants<ItemsControl>(view), control =>
            BindingOperations.GetBinding(control, ItemsControl.ItemsSourceProperty)?.Path.Path == source);
        var count = 0;
        foreach (var card in cards)
        {
            var container = items.ItemContainerGenerator.ContainerFromItem(card);
            Assert.NotNull(container);
            Assert.Contains(Descendants<Border>(container), border => ReferenceEquals(view.FindResource("VirgilHudCard"), border.Style));
            count++;
        }

        output.WriteLine($"{source} — {count} cartes rendues.");
    }

    private static XElement Load() => XElement.Load(Path.Combine(TestRepositoryRoot.FindRepositoryRoot(),
        "src", "Virgil.App", "Views", "UpdatesView.xaml"));

    private static IEnumerable<XElement> Elements(XElement root, string tag) =>
        root.Descendants().Where(element => element.Name.LocalName == tag);

    private static string? Name(XElement element) => (string?)element.Attribute(X + "Name");

    private static XElement Named(XElement root, string name) => ByAttribute(root, X + "Name", name);

    private static XElement ByAttribute(XElement root, XName name, string value) =>
        Assert.Single(root.Descendants(), element => (string?)element.Attribute(name) == value);

    private static void Match(XElement actual, string expected, bool includeChildren = false, params string[] ignore)
    {
        var expectedElement = XElement.Parse($"""
            <scope xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                   xmlns:x="{X}" xmlns:controls="clr-namespace:Virgil.App.Controls">{expected}</scope>
            """).Elements().Single();
        var normalizedExpected = Normalize(expectedElement, includeChildren);
        var normalizedActual = Normalize(actual, includeChildren, ignore);
        Assert.Equal(normalizedExpected.ToString(), normalizedActual.ToString());
    }

    private static XElement Normalize(XElement element, bool includeChildren, params string[] ignore) =>
        new(element.Name,
            element.Attributes().Where(a => !a.IsNamespaceDeclaration && !ignore.Contains(a.Name.LocalName))
                .OrderBy(a => a.Name.ToString(), StringComparer.Ordinal),
            includeChildren ? element.Elements().Select(child => Normalize(child, true)) : null);

    private static Window Show(FrameworkElement content)
    {
        var window = new Window { Content = content, Width = 1600, Height = 1100,
            Background = (Brush)Application.Current.FindResource("App.BackgroundBrush"),
            Foreground = (Brush)Application.Current.FindResource("App.TextPrimaryBrush"),
            FontFamily = new FontFamily("Segoe UI"), ShowInTaskbar = false };
        window.Show();
        content.Measure(new Size(1600, 1100));
        content.Arrange(new Rect(0, 0, 1600, 1100));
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

    private static readonly string[] ExpectedNames =
    [
        "CancelSequenceButton",
        "CloseUpdatesReportButton",
        "DriversListPanel",
        "DriversStatusText",
        "ExecuteUpdateButton",
        "InspectDriversButton",
        "OpenWindowsUpdateButton",
        "OverallStatusText",
        "ReturnHomeButton",
        "RunSelectedButton",
        "ScanUpdatesButton",
        "SkipUpdateButton",
        "UpdateValidationOverlay",
        "UpdatesListPanel",
        "UpdatesMiniCore",
        "UpdatesReportOverlay",
        "UpdatesReportText",
        "UpdatesStatusText",
        "ValidationCommandText",
        "ValidationCore",
        "ValidationDetailsText",
        "ValidationSafetyText",
        "ValidationTitleText",
        "ViewUpdatesReportButton",
        "WindowsUpdateStatusText",
        "WingetStatusText",
    ];

    private static readonly string[] ExpectedLabels =
    [
        "ACTIONS PRÉVUES",
        "APPLICATIONS",
        "Annuler la séquence",
        "DÉTAILS",
        "EXAMINER LES PILOTES",
        "Examiner les pilotes",
        "FERMER",
        "Fermer le rapport mises à jour",
        "GARDE-FOUS",
        "INSTALLER LE MODULE WINGET",
        "MISES À JOUR",
        "Mini noyau Virgil mises à jour",
        "Mini noyau validation mise à jour",
        "OUVRIR WINDOWS UPDATE",
        "Ouvrir Steam",
        "Ouvrir Windows Update",
        "Ouvrir le Microsoft Store",
        "PILOTES",
        "Passer cette mise à jour",
        "RAPPORT MISES À JOUR",
        "RETOUR",
        "Retour accueil",
        "SCANNER LES MISES À JOUR",
        "Scanner les mises à jour",
        "TOUT ANNULER",
        "TOUT METTRE À JOUR",
        "Tout mettre à jour",
        "VIRGIL",
        "VOIR LE RAPPORT",
        "Valider cette mise à jour",
        "Voir le rapport mises à jour",
        "WINDOWS UPDATE",
        "WINGET",
        "ÉTAT GLOBAL",
    ];
}
