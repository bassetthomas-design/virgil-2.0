using System.Xml.Linq;
using Virgil.App.Speech;
using Virgil.App.ViewModels;
using Virgil.Contracts;
using Virgil.Core.Settings;
using Xunit;

namespace Virgil.Tests;

[CollectionDefinition("Virgil tone", DisableParallelization = true)]
public sealed class VirgilToneCollection;

[Collection("Virgil tone")]
public sealed class LotT1ToneTests
{
    [Fact]
    public void Catalogue_has_exactly_six_short_lists_without_forbidden_claims()
    {
        string[] keys =
        [
            "CancelledTaquin", "NeutralTaquin", "RunningTaquin", "SucceededTaquin", "WelcomeSober", "WelcomeTaquin"
        ];
        string[] forbidden =
        [
            "à jour", "terminé", "réussi", "tout est", "plus rien à faire", "aucun problème",
            "tout va bien", "Écoulé", "WinGet", "HUD", "Idle", "state", " COM", "commande"
        ];
        Assert.Equal(keys, VirgilToneLines.Lists.Keys.Order(StringComparer.Ordinal));
        foreach (var lines in VirgilToneLines.Lists.Values)
        {
            Assert.Equal(3, lines.Length);
            foreach (var line in lines)
            {
                Assert.InRange(line.Length, 1, 90);
                foreach (var word in forbidden)
                {
                    var comparison = word == " COM" ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                    Assert.DoesNotContain(word, line, comparison);
                }
            }
        }
    }

    [Theory]
    [InlineData(VirgilTone.Cynique, "Welcome", "Humour")]
    [InlineData(VirgilTone.Taquin, "WelcomeTaquin", "Taquin")]
    [InlineData(VirgilTone.Sobre, "WelcomeSober", "Sober")]
    public void Draws_from_the_selected_catalogue_and_keeps_risk_messages_sober(
        string tone, string welcome, string suffix)
    {
        try
        {
            VirgilToneState.Set(tone);
            var clock = new LotFSpeechTests.Clock();
            var picker = new VirgilLinePicker(clock);
            var day = clock.GetLocalNow().DayOfYear;
            var draws = new (string List, Func<string> Pick)[]
            {
                (welcome, () => picker.Pick("Welcome")),
                ("Running" + suffix, () => picker.PickRunning(true)),
                ("Succeeded" + suffix, () => picker.PickFinal(OperationFinalState.Succeeded, true)),
                ("Cancelled" + suffix, () => picker.PickFinal(OperationFinalState.Cancelled, true)),
                ("Neutral" + suffix, () => picker.PickFinal(OperationFinalState.Neutral, true)),
                ("RunningSober", () => picker.PickRunning(false)),
                ("SucceededSober", () => picker.PickFinal(OperationFinalState.Succeeded, false)),
                ("CancelledSober", () => picker.PickFinal(OperationFinalState.Cancelled, false)),
                ("NeutralSober", () => picker.PickFinal(OperationFinalState.Neutral, false)),
                ("NeedsReview", () => picker.PickFinal(OperationFinalState.NeedsReview, true)),
                ("Failed", () => picker.PickFinal(OperationFinalState.Failed, true))
            };
            for (var draw = 0; draw < 4; draw++)
            {
                foreach (var (list, pick) in draws)
                {
                    var lines = VirgilToneLines.Lists.TryGetValue(list, out var variants)
                        ? variants
                        : LotFSpeechTests.Expected[list];
                    Assert.Equal(lines[(day + draw) % lines.Length], pick());
                }
            }
        }
        finally { VirgilToneState.Set(VirgilTone.Cynique); }
    }

    [Fact]
    public void Resolves_the_tone_at_each_draw_and_keeps_the_counter_for_the_requested_key()
    {
        try
        {
            var clock = new LotFSpeechTests.Clock();
            var picker = new VirgilLinePicker(clock);
            var day = clock.GetLocalNow().DayOfYear;
            VirgilToneState.Set(VirgilTone.Cynique);
            Assert.Equal(LotFSpeechTests.Expected["RunningHumour"][day % 3], picker.PickRunning(true));
            VirgilToneState.Set(VirgilTone.Sobre);
            Assert.Equal(LotFSpeechTests.Expected["RunningSober"][(day + 1) % 3], picker.PickRunning(true));
            Assert.Equal(LotFSpeechTests.Expected["RunningSober"][day % 3], picker.PickRunning(false));
            VirgilToneState.Set(VirgilTone.Taquin);
            Assert.Equal(VirgilToneLines.Lists["RunningTaquin"][(day + 2) % 3], picker.PickRunning(true));
        }
        finally { VirgilToneState.Set(VirgilTone.Cynique); }
    }

    [Fact]
    public async Task Applies_the_saved_tone_then_persists_a_new_choice_with_other_settings()
    {
        try
        {
            var settings = new FakeSettings();
            var original = settings.Current;
            var model = new ToneSettingsViewModel(settings);
            Assert.True(model.IsTaquin);
            Assert.False(model.IsSobre);
            Assert.False(model.IsCynique);
            Assert.Equal(VirgilTone.Taquin, VirgilToneState.Current);

            await model.SelectToneAsync(VirgilTone.Sobre, isChecked: true);

            Assert.Equal(1, settings.SaveCount);
            Assert.Equal(original with { VirgilTone = VirgilTone.Sobre }, settings.Current);
            Assert.True(model.IsSobre);
            Assert.False(model.IsTaquin);
            Assert.False(model.IsCynique);
            Assert.Equal(VirgilTone.Sobre, VirgilToneState.Current);
            Assert.Equal("Ton enregistré.", model.Status);
        }
        finally { VirgilToneState.Set(VirgilTone.Cynique); }
    }

    [Fact]
    public async Task Ignores_unchecking_and_restores_the_saved_choice_after_a_failed_write()
    {
        try
        {
            var settings = new FakeSettings(() => Task.FromException(new IOException()));
            var model = new ToneSettingsViewModel(settings);
            var notified = new List<string?>();
            model.PropertyChanged += (_, args) => notified.Add(args.PropertyName);
            await model.SelectToneAsync(VirgilTone.Sobre, isChecked: false);
            await model.SelectToneAsync(VirgilTone.Taquin, isChecked: true);
            Assert.Equal(0, settings.SaveCount);

            await model.SelectToneAsync(VirgilTone.Sobre, isChecked: true);

            Assert.Equal(1, settings.SaveCount);
            Assert.True(model.IsTaquin);
            Assert.False(model.IsSobre);
            Assert.Equal(VirgilTone.Taquin, settings.Current.VirgilTone);
            Assert.Equal(VirgilTone.Taquin, VirgilToneState.Current);
            Assert.Contains(nameof(model.IsTaquin), notified);
            Assert.Contains(nameof(model.IsSobre), notified);
            Assert.Equal("Impossible d’enregistrer le ton. Le choix précédent reste actif.", model.Status);
        }
        finally { VirgilToneState.Set(VirgilTone.Cynique); }
    }

    [Fact]
    public async Task Does_not_apply_a_tone_or_accept_another_selection_while_saving()
    {
        var write = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var settings = new FakeSettings(() => write.Task);
            var model = new ToneSettingsViewModel(settings);
            var saving = model.SelectToneAsync(VirgilTone.Sobre, isChecked: true);
            Assert.False(model.CanSelectTone);
            Assert.Equal(VirgilTone.Taquin, VirgilToneState.Current);

            await model.SelectToneAsync(VirgilTone.Cynique, isChecked: true);
            Assert.Equal(1, settings.SaveCount);
            write.SetResult();
            await saving;
            Assert.True(model.CanSelectTone);
            Assert.Equal(VirgilTone.Sobre, VirgilToneState.Current);
        }
        finally { VirgilToneState.Set(VirgilTone.Cynique); }
    }

    [Fact]
    public void Settings_panel_has_three_ordered_radios_and_uses_existing_styles()
    {
        var panel = XDocument.Load(AppPath("Views", "ToneSettingsPanel.xaml")).Root!;
        var presentation = panel.Name.Namespace;
        var radios = panel.Descendants(presentation + "RadioButton").ToArray();
        string[] tones = [VirgilTone.Sobre, VirgilTone.Taquin, VirgilTone.Cynique];
        Assert.Equal(tones, radios.Attributes("Content").Select(attribute => attribute.Value));
        Assert.All(radios, radio => Assert.Equal("VirgilTone", (string?)radio.Attribute("GroupName")));
        Assert.Equal(tones.Select(tone => $"{{Binding Is{tone}, Mode=OneWay}}"),
            radios.Attributes("IsChecked").Select(attribute => attribute.Value));
        Assert.All(radios, radio => Assert.Equal("Tone_Click", (string?)radio.Attribute("Click")));
        Assert.Empty(panel.Descendants(presentation + "ComboBox"));
        Assert.Empty(panel.Descendants().Attributes("Unchecked"));
        Assert.Equal("Ton de Virgil", (string?)panel.Attribute("AutomationProperties.Name"));
        var liveStatus = Assert.Single(panel.Descendants(), element =>
            (string?)element.Attribute("AutomationProperties.LiveSetting") == "Polite");
        Assert.Equal("{Binding Status}", (string?)liveStatus.Attribute("Text"));
        string[] styles = ["{StaticResource VirgilHudCard}", "{StaticResource VirgilHudSectionTitle}",
            "{StaticResource VirgilHudSecondaryText}"];
        Assert.Equal(styles, panel.Descendants().Attributes("Style").Select(attribute => attribute.Value).Distinct());
        var theme = XDocument.Load(AppPath("Themes", "TacticalHudTheme.xaml"));
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        foreach (var style in styles)
        {
            Assert.Contains(theme.Descendants().Attributes(xaml + "Key"),
                key => style == $"{{StaticResource {key.Value}}}");
        }
    }

    [Fact]
    public void Registers_the_tone_panel_and_reads_the_persisted_tone_from_the_assistant_source()
    {
        var settings = File.ReadAllText(AppPath("Views", "LocalAiSettingsPanel.xaml.cs"));
        var hosting = File.ReadAllText(AppPath("Hosting", "ServiceCollectionExtensions.cs"));
        Assert.Contains("ScrollViewer { Content: StackPanel content }", settings, StringComparison.Ordinal);
        Assert.Contains("content.Children.Insert(0, tonePanel);", settings, StringComparison.Ordinal);
        Assert.Contains("DataContext = viewModel;", settings, StringComparison.Ordinal);
        Assert.Contains("AddSingleton<ToneSettingsViewModel>()", hosting, StringComparison.Ordinal);
        Assert.Contains("AddSingleton<ToneSettingsPanel>()", hosting, StringComparison.Ordinal);
        Assert.Contains("() => sp.GetRequiredService<Virgil.Core.Settings.ISettingsService>().Current.VirgilTone", hosting,
            StringComparison.Ordinal);
    }

    private static string AppPath(string directory, string file) =>
        Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), "src", "Virgil.App", directory, file);

    private sealed class FakeSettings(Func<Task>? beforeSave = null) : ISettingsService
    {
        public VirgilSettings Current { get; private set; } = new()
        {
            VirgilTone = VirgilTone.Taquin,
            CheckVirgilUpdatesAtStartup = false,
            QuarantineRetentionDays = 17,
            MinimumLogLevel = "Warning"
        };
        public int SaveCount { get; private set; }

        public async Task SaveAsync(VirgilSettings settings, CancellationToken ct)
        {
            SaveCount++;
            if (beforeSave is not null) await beforeSave();
            Current = settings;
        }
    }
}
