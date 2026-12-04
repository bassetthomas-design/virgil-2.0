using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using FlaUI.Core.Definitions;
using FlaUI.Core.Exceptions;
using FlaUI.UIA3;
using Xunit;

namespace Virgil.UiTests;

public sealed class UiSession : IAsyncLifetime, IDisposable
{
    private static readonly (string Screen, string Navigation, string View)[] Screens =
    [
        ("accueil", "HomeNavButton", "MainScanButton"),
        ("scan", "ScanNavButton", "DeepScanButton"),
        ("nettoyage", "CleanupNavButton", "CleanupView"),
        ("diagnostic", "DiagnosticNavButton", "DiagnosticView"),
        ("ressources", "ResourcesNavButton", "ResourcesView"),
        ("applications", "ApplicationsNavButton", "ApplicationsView"),
        ("mises-a-jour", "UpdatesNavButton", "UpdatesView"),
        ("demarrage", "StartupNavButton", "StartupView"),
        ("reseau", "NetworkNavButton", "NetworkView"),
        ("reparation", "InterventionsNavButton", "InterventionsView"),
        ("rapports", "ReportsNavButton", "ReportsHistoryView")
    ];

    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentQueue<string> violations = new();
    private readonly ConcurrentQueue<(string Screen, double Milliseconds)> latencies = new();
    private readonly Dictionary<string, Exception?> screenResults = new(StringComparer.Ordinal);
    private readonly SessionFiles files = new();
    private readonly string fixtureTemp = Path.Combine(Path.GetTempPath(), "Virgil-ui-smoke-" + Guid.NewGuid().ToString("N"), "temp-lecture-seule");
    private readonly Lazy<Task> journey;
    private Process? process;
    private UIA3Automation? automation;
    private Window? window;
    private SafeUi? ui;
    private Task? observer;
    private Exception? scanError;
    private bool disposed;
    private volatile bool measureLatency;
    private volatile string currentScreen = "accueil";
    private Exception? recapError;
    private Exception? updatePreviewError;

    public UiSession() => journey = new Lazy<Task>(RunJourneyAsync);

    public double MaximumLatency => latencies.Select(s => s.Milliseconds).DefaultIfEmpty().Max();
    public double MedianLatency
    {
        get
        {
            var sorted = latencies.Select(s => s.Milliseconds).Order().ToArray();
            return sorted.Length == 0 ? 0 : sorted[sorted.Length / 2];
        }
    }

    public IEnumerable<string> LatencyReport() => latencies.GroupBy(s => s.Screen)
        .OrderBy(g => g.Key, StringComparer.Ordinal).Select(g =>
        {
            var samples = g.Select(s => s.Milliseconds).Order().ToArray();
            var p95 = samples[(int)Math.Ceiling(samples.Length * 0.95) - 1];
            return $"Latence {g.Key} : max {samples[^1]:F2} ms ; p95 {p95:F2} ms ; n={samples.Length}";
        });

    public async Task InitializeAsync()
    {
        Assert.True(OperatingSystem.IsWindows(), "La collection UI exige une session Windows interactive.");
        try
        {
            Directory.CreateDirectory(SessionFiles.ArtifactDirectory);
            using (var desktop = Capture.Screen())
            {
                desktop.ToFile(Path.Combine(SessionFiles.ArtifactDirectory, "session-desktop.png"));
                Assert.True(HasPixelVariance(desktop.Bitmap),
                    "Session Windows non interactive (capture noire) : les tests UI ne peuvent pas tourner sur ce runner");
            }

            files.Begin();
            // Start observing before launch, including startup elevation and error dialogs.
            observer = Task.Run(ObserveAsync);
            var executable = Environment.GetEnvironmentVariable("VIRGIL_APP_EXE");
            if (string.IsNullOrWhiteSpace(executable))
                executable = Path.Combine(SessionFiles.RepositoryRoot, "artifacts", "Virgil2", "Virgil.App.exe");
            executable = Path.GetFullPath(executable);
            Assert.True(File.Exists(executable), $"Exécutable publié introuvable : {executable}");
            // Un fichier ancien déterministe rend le récapitulatif accessible sans effet OS.
            Directory.CreateDirectory(fixtureTemp);
            var fixtureFile = Path.Combine(fixtureTemp, "temoin-smoke.tmp");
            await File.WriteAllTextAsync(fixtureFile, "Témoin de lecture seule : ne jamais nettoyer.");
            File.SetLastWriteTimeUtc(fixtureFile, DateTime.UtcNow.AddDays(-7));
            process = Process.Start(new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(executable)!,
                Environment = { ["TEMP"] = fixtureTemp, ["TMP"] = fixtureTemp }
            }) ?? throw new InvalidOperationException("Impossible de lancer Virgil.");
            automation = new UIA3Automation();
            await UntilAsync(() =>
            {
                Assert.False(process.HasExited, "Virgil a quitté avant l'ouverture de la fenêtre principale.");
                process.Refresh();
                return process.MainWindowHandle != IntPtr.Zero;
            }, TimeSpan.FromSeconds(60), "Fenêtre principale absente après 60 s.");
            window = automation.FromHandle(process.MainWindowHandle).AsWindow();
            // Also used when Set-DisplayResolution is unavailable on the hosted runner.
            window.Patterns.Transform.Pattern.Move(0, 0);
            window.Patterns.Transform.Pattern.Resize(1600, 900);
            ui = new SafeUi(InvokeAsync);
            await WaitVisibleAsync("HomeNavButton");
            await UntilAsync(() => window.Properties.ItemStatus.ValueOrDefault == "Prêt",
                TimeSpan.FromSeconds(60), "Fenêtre non prête après le premier rendu et Idle.");
            AssertHealthy();
        }
        catch
        {
            // xUnit may not call Dispose after a failed fixture initialization.
            await DisposeAsync();
            throw;
        }
    }

    public Task RunAsync() => journey.Value;

    private async Task RunJourneyAsync()
    {
        measureLatency = true;
        // A single ordered journey, shared results, no dependency on xUnit's test order.
        for (var i = 0; i < Screens.Length; i++)
        {
            var screen = Screens[i];
            currentScreen = screen.Screen;
            try
            {
                SampleLatency();
                await ui!.Click(screen.Navigation);
                // Injected *ModuleView fields have no x:Name. WPF's
                // UserControlAutomationPeer exposes their concrete class names.
                await UntilAsync(() => screen.View.EndsWith("View", StringComparison.Ordinal)
                    ? window!.FindAllDescendants(cf => cf.ByClassName(screen.View)).Any(IsVisible)
                    : Visible(screen.View), TimeSpan.FromSeconds(60), $"Vue invisible : {screen.View}");
                SampleLatency();
                AssertHealthy();
                SaveWindow($"{i + 1:00}-{screen.Screen}.png");
                screenResults[screen.Screen] = null;
            }
            catch (Exception exception)
            {
                screenResults[screen.Screen] = exception;
            }
            finally
            {
                if (screen.Screen == "scan" && Visible("DeepScanButton"))
                    await ui!.Click("CancelProtocolButton");
            }
        }

        currentScreen = "plan-mises-a-jour";
        try
        {
            await ui!.Click("UpdatesNavButton");
            var before = SessionFiles.SnapshotReports();
            var previewElapsed = Stopwatch.StartNew();
            await ui.Click("RunSelectedButton");
            var drivers = await WaitForDriverPreviewAsync(previewElapsed);
            Assert.Equal(FlaUI.Core.Definitions.ToggleState.On, drivers.Patterns.Toggle.Pattern.ToggleState.Value);
            SaveWindow("14-plan-mises-a-jour.png");
            await ui.Click("SkipUpdateButton");
            await UntilAsync(() => !Visible("SkipUpdateButton"), TimeSpan.FromSeconds(10), "Aperçu toujours ouvert.");
            Assert.Equal(before, SessionFiles.SnapshotReports());
            AssertHealthy();
        }
        catch (Exception exception) { updatePreviewError = exception; }

        currentScreen = "recap-nettoyage";
        try
        {
            await ui!.Click("CleanupNavButton");
            await ui.Click("AnalyzeZonesButton");
            await ui.Click("LaunchCleanupButton");
            var owner = window!.Properties.NativeWindowHandle.Value;
            try
            {
                Window? review = null;
                AutomationElement? summary = null;
                await UntilAsync(() =>
                {
                    var reviewHandle = FindCleanupReview(owner);
                    if (reviewHandle == IntPtr.Zero) return false;

                    // An owned WPF window can be absent from the desktop's UIA control view.
                    review = automation!.FromHandle(reviewHandle).AsWindow();
                    var tree = review.FindFirstDescendant(cf => cf.ByAutomationId("CleanupReviewTree"));
                    summary = review.FindFirstDescendant(cf => cf.ByAutomationId("CleanupConfirmationSummaryText"));
                    if (tree is null || summary is null || !IsVisible(tree) || !IsVisible(summary) ||
                        string.IsNullOrWhiteSpace(summary.Name)) return false;

                    var bounds = summary.BoundingRectangle;
                    var frame = review.BoundingRectangle;
                    return bounds.Left >= frame.Left && bounds.Top >= frame.Top &&
                        bounds.Right <= frame.Right && bounds.Bottom <= frame.Bottom;
                }, TimeSpan.FromSeconds(15), "Récapitulatif du nettoyage absent, vide ou hors capture.");
                Assert.NotNull(review);

                using var capture = Capture.Element(review);
                const string filename = "12-recap-nettoyage.png";
                Assert.True(HasPixelVariance(capture.Bitmap), $"Capture uniforme/noire : {filename}");
                capture.ToFile(Path.Combine(SessionFiles.ArtifactDirectory, filename));
            }
            finally
            {
                // WM_CLOSE follows the modal's cancellation path, including if capture fails.
                var openReview = FindCleanupReview(owner);
                if (openReview != IntPtr.Zero) RequestWindowClose(openReview);
                await UntilAsync(() => FindCleanupReview(owner) == IntPtr.Zero && IsWindowEnabled(owner),
                    TimeSpan.FromSeconds(10), "La confirmation est toujours ouverte ou sa fenêtre propriétaire est désactivée.");
            }
            AssertHealthy();
        }
        catch (Exception exception) { recapError = exception; }

        currentScreen = "scan-approfondi";
        try
        {
            await ui!.Click("ScanNavButton");
            await WaitVisibleAsync("DeepScanButton");
            var reportsBeforeCancelledScan = SessionFiles.SnapshotReports();
            await ui.Click("DeepScanButton");
            await UntilAsync(() => Visible("ScanCancelButton"), TimeSpan.FromSeconds(10), "Panneau de progression absent.");
            var cancel = Find("ScanCancelButton")!;
            Assert.True(cancel.IsEnabled);
            Assert.Contains(window!.FindAllDescendants(), element => element.Name?.StartsWith("Écoulé :", StringComparison.Ordinal) == true);
            var card = Find("ScanCentralCard") ?? throw new InvalidOperationException("Carte centrale du Scan absente de l’arbre UIA.");
            var elapsed = Assert.Single(card.FindAllDescendants(), element =>
                element.Name?.StartsWith("Écoulé :", StringComparison.Ordinal) == true && !element.IsOffscreen);
            var windowBounds = window!.BoundingRectangle;
            var cardBounds = card.BoundingRectangle;
            Assert.True(windowBounds.Width > 0 && windowBounds.Height > 0, "Rectangle de fenêtre vide.");
            Assert.True(cardBounds.Width > 0 && cardBounds.Height > 0, "Rectangle de carte Scan vide.");
            foreach (var element in new[] { elapsed, cancel })
            {
                var bounds = element.BoundingRectangle;
                Assert.True(bounds.Width > 0 && bounds.Height > 0, $"Rectangle vide : {element.Name}.");
                Assert.True(bounds.Left >= windowBounds.Left && bounds.Top >= windowBounds.Top &&
                    bounds.Right <= windowBounds.Right && bounds.Bottom <= windowBounds.Bottom,
                    $"Contrôle Scan rogné par la fenêtre : {element.Name} ({bounds}, fenêtre {windowBounds}).");
                Assert.True(bounds.Left >= cardBounds.Left && bounds.Top >= cardBounds.Top &&
                    bounds.Right <= cardBounds.Right && bounds.Bottom <= cardBounds.Bottom,
                    $"Contrôle Scan rogné par la carte centrale : {element.Name} ({bounds}, carte {cardBounds}).");
            }
            // The progress screenshot must also prove the Communication messages use accents.
            var communication = string.Join("\n", window!.FindAllDescendants().Select(element => element.Name));
            Assert.Contains("Protocole d'analyse initialisé.", communication);
            Assert.Contains("Analyse système en cours.", communication);
            SaveWindow("13-scan-progression.png");
            await ui.Click("ScanCancelButton");
            await UntilAsync(() => Find("HomeNavButton")!.IsEnabled && window!.FindAllDescendants().Any(element =>
                element.Name?.Contains("Analyse annulée", StringComparison.Ordinal) == true),
                TimeSpan.FromSeconds(1), "Annuler ne rend pas la main en une seconde.");
            Assert.Equal(reportsBeforeCancelledScan, SessionFiles.SnapshotReports());
            await ui.Click("ScanNavButton");
            await WaitVisibleAsync("DeepScanButton");
            await ui.Click("DeepScanButton");
            // Invoke dispatches the async handler. Navigation is disabled synchronously
            // before its first await, so this proves the scan actually started.
            await UntilAsync(() => !Find("HomeNavButton")!.IsEnabled,
                TimeSpan.FromSeconds(2), "Le scan approfondi n'a pas démarré.");
            await UntilAsync(() => Find("HomeNavButton")!.IsEnabled,
                TimeSpan.FromSeconds(120), "Le scan approfondi dépasse 120 s.");
            // Chat entries prepend "[VIRGIL]\n" to the completion message.
            await UntilAsync(() => window!.FindAllDescendants().Any(element =>
                element.Name?.Contains("Analyse approfondie terminée.", StringComparison.Ordinal) == true),
                TimeSpan.FromSeconds(5), "Le scan approfondi n'a pas annoncé sa fin réussie.");
            AssertHealthy();
            // Un rapport a été produit : redémarrer prouve que l’état local n’attend pas le réseau.
            measureLatency = false;
            var startInfo = process!.StartInfo;
            var handle = window!.Properties.NativeWindowHandle.Value;
            await UntilAsync(() => IsWindowEnabled(handle), TimeSpan.FromSeconds(10),
                "Fenêtre principale désactivée après le scan approfondi.");
            RequestWindowClose(handle);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            process = Process.Start(startInfo) ?? throw new InvalidOperationException("Redémarrage smoke impossible.");
            await UntilAsync(() =>
            {
                process.Refresh();
                return !process.HasExited && process.MainWindowHandle != IntPtr.Zero;
            }, TimeSpan.FromSeconds(60), "Fenêtre absente au redémarrage.");
            window = automation!.FromHandle(process.MainWindowHandle).AsWindow();
            await UntilAsync(() => window.Properties.ItemStatus.ValueOrDefault == "Prêt",
                TimeSpan.FromSeconds(60), "Fenêtre non prête au redémarrage.");
            var readyAt = Stopwatch.StartNew();
            await UntilAsync(() => Find("LastReportButton")?.IsEnabled == true,
                TimeSpan.FromSeconds(2), "DERNIER RAPPORT attend plus de 2 s après Prêt.");
            Assert.True(readyAt.Elapsed <= TimeSpan.FromSeconds(2));
            AssertHealthy();
        }
        catch (Exception exception)
        {
            scanError = exception;
        }
        measureLatency = false;
        files.CollectLogs();
    }

    public void AssertScreen(string screen)
    {
        Assert.True(screenResults.TryGetValue(screen, out var error), $"Écran non parcouru : {screen}");
        Assert.True(error is null, $"Écran {screen} : {error}");
    }

    public void AssertResponsive()
    {
        foreach (var screen in Screens) AssertScreen(screen.Screen);
        Assert.True(scanError is null, $"Scan approfondi : {scanError}");
        Assert.True(recapError is null, $"Récapitulatif : {recapError}");
        Assert.NotEmpty(latencies);
        Assert.True(MaximumLatency <= 500, $"Latence UI max : {MaximumLatency:F0} ms (limite 500 ms)");
    }

    public void AssertHealthy()
    {
        Assert.NotNull(process);
        Assert.False(process.HasExited, "Le processus Virgil a quitté pendant les tests.");
        files.CollectLogs();
        Assert.True(files.ErrorLines.Count == 0, string.Join(Environment.NewLine, files.ErrorLines));
        Assert.True(violations.IsEmpty, string.Join(Environment.NewLine, violations));
    }

    public void AssertNoSideEffects()
    {
        Assert.Null(updatePreviewError);
        Assert.True(recapError is null, $"Récapitulatif : {recapError}");
        AssertHealthy();
        files.AssertQuarantineUnchanged();
        Assert.Equal("Témoin de lecture seule : ne jamais nettoyer.",
            File.ReadAllText(Path.Combine(fixtureTemp, "temoin-smoke.tmp")));
        Assert.False(Directory.Exists(Path.Combine(SessionFiles.ArtifactDirectory, "temp-lecture-seule")));
        var expected = Screens.Select((screen, i) => $"{i + 1:00}-{screen.Screen}.png")
            .Append("12-recap-nettoyage.png").Append("13-scan-progression.png").Append("14-plan-mises-a-jour.png").Append("session-desktop.png").Order(StringComparer.Ordinal).ToArray();
        var actual = Directory.EnumerateFiles(SessionFiles.ArtifactDirectory, "*.png")
            .Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(expected, actual);
    }

    private async Task<AutomationElement> WaitForDriverPreviewAsync(Stopwatch elapsed)
    {
        const string driverId = "UpdatePlanStep.Drivers";
        const string driverName = "Windows Update : pilotes (jusqu'à 3 passes)";
        const string title = "TOUT METTRE À JOUR";
        string observed = "aucune observation";
        try
        {
            var opening = Stopwatch.StartNew();
            while (true)
            {
                var skip = Find("SkipUpdateButton");
                var heading = Find("ValidationTitleText");
                if (skip is not null && IsVisible(skip) && heading is not null && IsVisible(heading) && heading.Name == title)
                    break;
                observed = $"annulation : {Describe(skip)}, titre : {Describe(heading)}";
                if (opening.Elapsed >= TimeSpan.FromSeconds(120))
                    Assert.Fail($"Aperçu « {title} » avec bouton d’annulation visible attendu sous 120 s. Observé : {observed}.");
                await Task.Delay(100);
            }

            var walker = automation!.TreeWalkerFactory.GetRawViewWalker();
            var visibility = Stopwatch.StartNew();
            do
            {
                var rows = window!.FindAllDescendants(cf => cf.ByAutomationId(driverId));
                // L’identifiant est partagé par le BIOS et les paquets de pilotes du fabricant.
                var candidates = rows.Where(row => row.Name == driverName && row.IsEnabled
                    && row.Patterns.Toggle.IsSupported).ToArray();
                observed = $"{candidates.Length} case(s) correspondante(s) ; {string.Join(" | ", rows.Select(Describe))}";
                if (candidates.Length == 1)
                {
                    var drivers = candidates[0];
                    if (IsVisible(drivers)) return drivers;
                    for (var parent = walker.GetParent(drivers); parent is not null; parent = walker.GetParent(parent))
                    {
                        if (!parent.Patterns.Scroll.TryGetPattern(out var scroll) ||
                            !scroll.VerticallyScrollable.ValueOrDefault) continue;

                        // Le motif UIA Scroll révèle la ligne sans cliquer ni modifier la sélection.
                        var percent = scroll.VerticalScrollPercent.ValueOrDefault;
                        observed += $" ; défilement vertical : {percent:F1} %";
                        if (percent < 100)
                            scroll.Scroll(ScrollAmount.NoAmount, ScrollAmount.SmallIncrement);
                        break;
                    }
                }
                await Task.Delay(100);
            } while (visibility.Elapsed < TimeSpan.FromSeconds(10));

            Assert.Fail($"Case unique et visible « {driverName} » attendue sous 10 s, activée et avec le motif Toggle. Observé : {observed}.");
            throw new InvalidOperationException("Attente de la case pilotes échouée.");
        }
        catch (Exception)
        {
            var rows = window!.FindAllDescendants()
                .Where(row => row.Properties.AutomationId.ValueOrDefault?.StartsWith("UpdatePlanStep.", StringComparison.Ordinal) == true);
            File.WriteAllLines(Path.Combine(SessionFiles.ArtifactDirectory, "14-plan-mises-a-jour-diagnostic.txt"),
                new[] { $"Temps écoulé : {elapsed.Elapsed}", $"Dernière observation : {observed}",
                    $"SkipUpdateButton : {Describe(Find("SkipUpdateButton"))}" }.Concat(rows.Select(Describe)),
                new System.Text.UTF8Encoding(false));
            throw;
        }
    }

    private static string Describe(AutomationElement? element)
    {
        if (element is null) return "absent";
        var toggle = element.Patterns.Toggle.TryGetPattern(out var pattern)
            ? pattern.ToggleState.ValueOrDefault.ToString() : "non pris en charge";
        return $"AutomationId={element.Properties.AutomationId.ValueOrDefault}, nom={element.Name}, " +
            $"IsOffscreen={element.IsOffscreen}, rectangle={element.BoundingRectangle}, Toggle={toggle}, IsEnabled={element.IsEnabled}";
    }

    private AutomationElement? Find(string id) => window!.FindFirstDescendant(cf => cf.ByAutomationId(id));
    private static bool IsVisible(AutomationElement element) => !element.IsOffscreen &&
        element.BoundingRectangle.Width > 0 && element.BoundingRectangle.Height > 0;
    private bool Visible(string id) => Find(id) is { } element && IsVisible(element);

    private Task WaitVisibleAsync(string id) => UntilAsync(() => Visible(id),
        TimeSpan.FromSeconds(60), $"Vue/contrôle UIA invisible : {id}");

    private async Task InvokeAsync(string id)
    {
        await UntilAsync(() =>
        {
            var control = Find(id);
            if (control is null || !IsVisible(control) || !control.IsEnabled) return false;
            try
            {
                control.Patterns.Invoke.Pattern.Invoke();
                return true;
            }
            catch (ElementNotEnabledException)
            {
                // The provider can disable the control between IsEnabled and Invoke.
                return false;
            }
        }, TimeSpan.FromSeconds(60), $"Bouton UIA indisponible : {id}");
    }

    private static IntPtr FindCleanupReview(IntPtr owner)
    {
        const uint ownerWindow = 4;
        var review = IntPtr.Zero;
        EnumWindows((handle, _) =>
        {
            if (GetWindow(handle, ownerWindow) != owner || !IsWindowVisible(handle)) return true;
            var title = new StringBuilder(128);
            GetWindowText(handle, title, title.Capacity);
            if (title.ToString() != "Confirmer le nettoyage") return true;
            review = handle;
            return false;
        }, IntPtr.Zero);
        return review;
    }

    private static void RequestWindowClose(IntPtr handle)
    {
        const uint closeMessage = 0x0010;
        Assert.True(PostMessage(handle, closeMessage, IntPtr.Zero, IntPtr.Zero),
            $"Impossible de demander la fermeture de la fenêtre 0x{handle:X}.");
    }

    private delegate bool EnumWindowsCallback(IntPtr handle, IntPtr state);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr state);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr handle, uint command);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr handle, StringBuilder title, int capacity);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(IntPtr handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);

    private static async Task UntilAsync(Func<bool> condition, TimeSpan timeout, string message)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            if (condition()) return;
            await Task.Delay(100);
        } while (timer.Elapsed < timeout);
        Assert.Fail(message);
    }

    private void SaveWindow(string filename)
    {
        using var capture = Capture.Element(window!);
        capture.ToFile(Path.Combine(SessionFiles.ArtifactDirectory, filename));
        Assert.True(HasPixelVariance(capture.Bitmap), $"Capture uniforme/noire : {filename}");
    }

    private static bool HasPixelVariance(System.Drawing.Bitmap bitmap)
    {
        // Sample all areas, including the interior. Uniform captures have zero variance.
        double sum = 0, squares = 0;
        var count = 0;
        for (var y = bitmap.Height / 10; y < bitmap.Height * 9 / 10; y += Math.Max(1, bitmap.Height / 100))
        for (var x = bitmap.Width / 10; x < bitmap.Width * 9 / 10; x += Math.Max(1, bitmap.Width / 100))
        {
            var pixel = bitmap.GetPixel(x, y);
            var value = (pixel.R + pixel.G + pixel.B) / 3d;
            sum += value;
            squares += value * value;
            count++;
        }
        return count > 0 && squares / count - Math.Pow(sum / count, 2) > 1;
    }

    private async Task ObserveAsync()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                NativeUi.ObserveForbiddenProcesses(violations);
                NativeUi.ObserveForbiddenWingetCommands(violations);
                if (process is { HasExited: false })
                {
                    NativeUi.ObserveErrorDialogs(process.Id, violations);
                    process.Refresh();
                    if (measureLatency && process.MainWindowHandle != IntPtr.Zero)
                    {
                        SampleLatency();
                    }
                }
                await Task.Delay(100, stop.Token);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception exception) { violations.Enqueue($"Sonde de session : {exception}"); }
    }

    private void SampleLatency()
    {
        try
        {
            var screen = currentScreen;
            latencies.Enqueue((screen, NativeUi.MeasureLatency(process!.MainWindowHandle)));
        }
        catch (Exception exception) { violations.Enqueue(exception.Message); }
    }

    public async Task DisposeAsync()
    {
        try
        {
            Dispose();
            if (observer is not null) await observer;
        }
        finally
        {
            files.CollectLogs();
            if (files.Started)
            {
                files.AssertQuarantineUnchanged();
                Assert.True(violations.IsEmpty, string.Join(Environment.NewLine, violations));
            }
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        stop.Cancel();
        try
        {
            if (process is { HasExited: false }) process.Kill(entireProcessTree: true);
        }
        finally
        {
            automation?.Dispose();
            // The observer still owns its Process reference until DisposeAsync awaits it.
        }
    }
}

