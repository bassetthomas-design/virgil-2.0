using System.Globalization;
using System.Xml.Linq;
using static Virgil.Tests.TestRepositoryRoot;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Virgil.App.Views;
using Xunit;
using Xunit.Abstractions;

namespace Virgil.Tests;

[Trait("Category", "Windows")]
[Collection("Confirmation modale Nettoyage")]
public sealed class ThemeContrastTests(ITestOutputHelper output)
{
    private static readonly Lazy<Task<Dispatcher>> Sta = new(StartSta);

    [Fact]
    public Task Theme_text_brushes_meet_wcag_aa_on_theme_backgrounds() => OnSta(() =>
    {
        var theme = Application.Current.Resources;
        // App.TextDisabledBrush : texte désactivé, exempté par WCAG 1.4.3.
        var texts = new[] { "App.TextPrimaryBrush", "App.TextSecondaryBrush", "App.AccentBrush", "App.AccentLightBrush",
            "App.AccentSoftBrush", "App.AlertBrush", "App.SuccessBrush", "TextPrimaryBrush", "TextSecondaryBrush" };
        var backgrounds = new[] { "App.BackgroundBrush", "App.SecondaryBackgroundBrush", "App.PanelBrush", "App.CardBrush" };
        var failures = new List<string>();
        foreach (var text in texts)
        foreach (var background in backgrounds)
        {
            var fg = ((SolidColorBrush)theme[text]).Color;
            var bg = ((SolidColorBrush)theme[background]).Color;
            var ratio = ContrastChecker.Ratio(fg, bg);
            if (ratio < 4.5) failures.Add($"{text} {fg} / {background} {bg} : {ratio:F2}:1");
        }
        Assert.Equal(21, ContrastChecker.Ratio(Colors.Black, Colors.White), 8);
        Assert.Equal(1, ContrastChecker.Ratio(Colors.White, Colors.White), 8);
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Cleanup_view_text_meets_wcag_aa() => OnSta(async () =>
    {
        var vm = await CleanupViewModelTests.ContrastFixture();
        var view = new CleanupView(vm);
        var window = Show(view);
        try
        {
            var headers = Descendants<Expander>(view).Where(e => e.DataContext is Virgil.App.ViewModels.CleanupCategoryItem).ToArray();
            Assert.Equal(3, headers.Length);
            var restes = Assert.Single(headers, h => h.Header.ToString()!.StartsWith("Restes de logiciels désinstallés", StringComparison.Ordinal));
            Assert.Contains("(20)", restes.Header.ToString());
            restes.IsExpanded = true;
            window.UpdateLayout();
            var blocks = Descendants<TextBlock>(view).Where(IsVisibleText).ToArray();
            Assert.Contains(blocks, b => b.Text.StartsWith("Restes de logiciels désinstallés", StringComparison.Ordinal));
            Assert.Contains(blocks, b => b.Text == "Sélectionner toute la catégorie");
            Assert.Contains(blocks, b => b.Text.Contains("Ancien outil", StringComparison.Ordinal));
            Assert.Contains(blocks, b => b.Text == "TOUT SÉLECTIONNER");
            Assert.Contains(blocks, b => b.Text == "TOUT DÉSÉLECTIONNER");
            vm.SelectAllCommand.Execute(null);
            var pending = vm.LaunchCleanupSafeCommand.ExecuteAsync(null);
            try
            {
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                var dialog = Assert.Single(Application.Current.Windows.OfType<CleanupReviewWindow>(), item => item.IsVisible);
                var details = Assert.Single(Descendants<Expander>(dialog), item => Equals(item.Header, "Détails techniques"));
                details.IsExpanded = true;
                var review = Assert.IsType<Virgil.App.ViewModels.CleanupReviewViewModel>(vm.Review);
                Assert.Single(review.Categories, category => category.Title == "Restes de logiciels désinstallés").IsExpanded = true;
                dialog.UpdateLayout();
                var reviewBlocks = Descendants<TextBlock>(dialog).Where(IsVisibleText).ToArray();
                Assert.Contains(reviewBlocks, block => block.Text == "Détails techniques");
                Assert.Contains(reviewBlocks, block => block.Text == vm.ValidationNotTouched);
                Assert.Contains(reviewBlocks, block => block.Text == "Reste de logiciel · risque faible");
                var reviewFailures = reviewBlocks.Select(Measure).Where(measurement => measurement.Ratio < 4.5).ToArray();
                Assert.True(reviewFailures.Length == 0, string.Join(Environment.NewLine, reviewFailures.Select(measurement => measurement.Message)));
            }
            finally
            {
                vm.CancelDecisionCommand.Execute(null);
                await pending;
            }
            var failures = blocks.Select(Measure).Where(m => m.Ratio < 4.5).ToArray();
            Assert.True(failures.Length == 0, string.Join(Environment.NewLine, failures.Select(m => m.Message)));
            var header = Measure(Assert.Single(blocks, b => b.Text.StartsWith("Restes de logiciels désinstallés", StringComparison.Ordinal)));
            output.WriteLine($"En-tête catégorie après : {header.Ratio.ToString("F2", CultureInfo.GetCultureInfo("fr-FR"))}:1 ({header.Message})");
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task Checker_flags_the_alpha2_cleanup_header_pattern() => OnSta(() =>
    {
        // Ancien gabarit : ListBox natif, Expander avec style local sans BasedOn.
        var fixture = (ListBox)XamlReader.Parse("""
            <ListBox xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                     Background="Transparent" BorderThickness="0" HorizontalContentAlignment="Stretch">
              <Expander Header="Restes de logiciels désinstallés — 2,1 Go (20)">
                <!-- Fond sombre de l'alpha, indépendant du chrome natif clair du runner. -->
                <Expander.HeaderTemplate><DataTemplate>
                  <Border Background="{DynamicResource App.BackgroundBrush}"><TextBlock Text="{Binding}"/></Border>
                </DataTemplate></Expander.HeaderTemplate>
                <Expander.Style><Style TargetType="Expander"><Setter Property="IsExpanded" Value="False"/></Style></Expander.Style>
              </Expander>
            </ListBox>
            """);
        var window = Show(fixture);
        try
        {
            var header = Assert.Single(Descendants<TextBlock>(fixture), b => IsVisibleText(b) && b.Text.StartsWith("Restes", StringComparison.Ordinal));
            var before = Measure(header);
            Assert.True(before.Ratio < 4.5, before.Message);
            var expander = Assert.Single(Descendants<Expander>(fixture));
            expander.Style = new Style(typeof(Expander), (Style)Application.Current.FindResource(typeof(Expander)));
            window.UpdateLayout();
            // Le changement de style recrée le template : mesurer le nouveau TextBlock attaché.
            var correctedHeader = Assert.Single(Descendants<TextBlock>(fixture), b => IsVisibleText(b) && b.Text.StartsWith("Restes", StringComparison.Ordinal));
            var after = Measure(correctedHeader);
            Assert.True(after.Ratio >= 4.5, after.Message);
            output.WriteLine($"En-tête catégorie : {before.Ratio.ToString("F2", CultureInfo.GetCultureInfo("fr-FR"))}:1 avant → {after.Ratio.ToString("F2", CultureInfo.GetCultureInfo("fr-FR"))}:1 après");
            output.WriteLine($"Avant : {before.Message}; après : {after.Message}");
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData("Accueil", "MainWindow.xaml")]
    [InlineData("Scan", "MainWindow.xaml")]
    [InlineData("Nettoyage", "Views/CleanupView.xaml")]
    [InlineData("Diagnostic", "Views/DiagnosticView.xaml")]
    [InlineData("Ressources", "Views/ResourcesView.xaml")]
    [InlineData("Applications", "Views/ApplicationsView.xaml")]
    [InlineData("Mises à jour", "Views/UpdatesView.xaml")]
    [InlineData("Démarrage", "Views/StartupView.xaml")]
    [InlineData("Réseau", "Views/NetworkView.xaml")]
    [InlineData("Réparation", "Views/InterventionsView.xaml")]
    [InlineData("Rapports", "Views/ReportsHistoryView.xaml")]
    public Task All_eleven_views_render_text_with_wcag_aa_contrast(string screen, string path) => OnSta(async () =>
    {
        // Charge les vrais XAML et leurs templates, sans code-behind ni service OS.
        // Le test Nettoyage ci-dessus couvre aussi les lignes liées et dépliées.
        var document = XDocument.Load(Path.Combine(FindRepositoryRoot(), "src", "Virgil.App", path));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        foreach (var node in document.Descendants())
        {
            if (node.Name.NamespaceName.StartsWith("clr-namespace:Virgil.App", StringComparison.Ordinal)
                && !node.Name.NamespaceName.Contains(";assembly=", StringComparison.Ordinal))
                node.Name = XName.Get(node.Name.LocalName, node.Name.NamespaceName + ";assembly=Virgil.App");
            foreach (var attribute in node.Attributes().ToArray())
            {
                if (attribute.Name == x + "Class" || attribute.Name.LocalName is "Click" or "Loaded" or "Unloaded"
                    or "IsVisibleChanged" or "KeyDown" or "Closing" or "ContentRendered" or "Sorting")
                    attribute.Remove();
                else if (attribute.IsNamespaceDeclaration && attribute.Value.StartsWith("clr-namespace:Virgil.App", StringComparison.Ordinal)
                    && !attribute.Value.Contains(";assembly=", StringComparison.Ordinal))
                    attribute.Value += ";assembly=Virgil.App";
            }
        }
        var content = (FrameworkElement)XamlReader.Parse(document.ToString());
        if (screen == "Scan") ((UIElement)content.FindName("ScanProtocolOverlay")).Visibility = Visibility.Visible;
        var window = content as Window ?? Show(content);
        if (content is Window) window.Show();
        try
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var blocks = Descendants<TextBlock>(content).Where(IsVisibleText).Where(b => b.IsEnabled).ToArray();
            Assert.NotEmpty(blocks);
            var normal = blocks.Where(b => !IsLarge(b)).Select(Measure).ToArray();
            var large = blocks.Where(IsLarge).Select(Measure).ToArray();
            output.WriteLine($"Contraste {screen} : normal minimum {normal.Select(m => m.Ratio).DefaultIfEmpty(double.NaN).Min():F3}:1 (n={normal.Length}) ; grand minimum {large.Select(m => m.Ratio).DefaultIfEmpty(double.NaN).Min():F3}:1 (n={large.Length})");
            var failures = normal.Where(m => m.Ratio < 4.5).Concat(large.Where(m => m.Ratio < 3)).ToArray();
            Assert.True(failures.Length == 0, string.Join(Environment.NewLine, failures.Select(m => m.Message)));
        }
        finally { window.Close(); }
    });

    // WCAG : 18 pt (24 DIP), ou 14 pt (18,667 DIP) en gras.
    private static bool IsLarge(TextBlock block) => block.FontSize >= 24 ||
        (block.FontSize >= 56d / 3 && block.FontWeight.ToOpenTypeWeight() >= FontWeights.Bold.ToOpenTypeWeight());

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

    private static Task<Dispatcher> StartSta()
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                // Même fusion de dictionnaires que l'application compilée ; sans OnStartup ni services OS.
                var app = new Virgil.App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                if (app.Resources["App.TextPrimaryBrush"] is not SolidColorBrush ||
                    app.Resources["App.BackgroundBrush"] is not SolidColorBrush)
                    throw new InvalidOperationException("Dictionnaires du thème de l'application absents.");
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
                ready.SetResult(Dispatcher.CurrentDispatcher);
                Dispatcher.Run();
            }
            catch (Exception ex) { ready.TrySetException(ex); }
        }) { IsBackground = true, Name = "Contraste WPF STA" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task;
    }

    internal static async Task OnSta(Func<Task> action)
    {
        var dispatcher = await Sta.Value;
        await await dispatcher.InvokeAsync(action);
    }

    internal static Task OnStaWithin(TimeSpan budget, Func<CancellationToken, Task> action) =>
        OnSta(async () =>
        {
            using var deadline = new CancellationTokenSource(budget);
            await action(deadline.Token);
        });
}
