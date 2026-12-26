using System.Text.Json;
using Virgil.Contracts;
using Virgil.Core.LocalAi;
using Virgil.Infrastructure.Settings;
using Virgil.Infrastructure.Storage;
using Xunit;

namespace Virgil.Tests;

public sealed class LotT1ToneSettingsTests : IDisposable
{
    private const string SoberLine =
        "Ton : sobre, neutre et factuel, sans ironie ni humour. Jamais d’humour sur un danger.";
    private const string PlayfulLine =
        "Ton : taquin, léger et poli, une petite pointe d’humour au plus par réponse, sans moquerie. Jamais d’humour sur un danger.";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "VirgilTests", Guid.NewGuid().ToString("N"));
    private VirgilPaths Paths => new(_root, _root);

    [Theory]
    [InlineData("Sobre", VirgilTone.Sobre, true)]
    [InlineData("Taquin", VirgilTone.Taquin, true)]
    [InlineData("Cynique", VirgilTone.Cynique, true)]
    [InlineData("  sOBRE  ", VirgilTone.Sobre, true)]
    [InlineData("\ttAQUIN", VirgilTone.Taquin, true)]
    [InlineData("cYNIQUE ", VirgilTone.Cynique, true)]
    [InlineData(null, VirgilTone.Cynique, false)]
    [InlineData("", VirgilTone.Cynique, false)]
    [InlineData("  ", VirgilTone.Cynique, false)]
    [InlineData("inconnu", VirgilTone.Cynique, false)]
    public void Normalizes_only_known_tones(string? input, string expected, bool known)
    {
        Assert.Equal(expected, VirgilTone.Normalize(input));
        Assert.Equal(known, VirgilTone.IsKnown(input));
    }

    [Fact]
    public void Defaults_to_cynical_for_new_settings_and_a_missing_file()
    {
        var warnings = new List<string>();
        Assert.Equal(VirgilTone.Cynique, VirgilTone.Default);
        Assert.Equal(VirgilTone.Cynique, new VirgilSettings().VirgilTone);
        var legacy = Assert.IsType<VirgilSettings>(JsonSerializer.Deserialize<VirgilSettings>("""{"SchemaVersion":1}"""));
        Assert.Equal(VirgilTone.Cynique, legacy.VirgilTone);
        Assert.Equal(VirgilTone.Cynique, new JsonSettingsService(Paths, warnings.Add).Current.VirgilTone);
        Assert.False(File.Exists(Paths.SettingsFile));
        Assert.Empty(warnings);
    }

    [Theory]
    [InlineData("")]
    [InlineData(""", "VirgilTone": "inconnu" """)]
    [InlineData(""", "VirgilTone": "" """)]
    [InlineData(""", "VirgilTone": null """)]
    public void Reads_legacy_or_invalid_tones_without_rewriting_or_warning(string toneField)
    {
        var paths = Paths;
        paths.EnsureSettingsDirectory();
        var json = """{"SchemaVersion":1,"CheckVirgilUpdatesAtStartup":false,"QuarantineRetentionDays":12,"MinimumLogLevel":"Debug" """
            + toneField + "}";
        File.WriteAllText(paths.SettingsFile, json);
        var warnings = new List<string>();

        var service = new JsonSettingsService(paths, warnings.Add);

        Assert.Equal(VirgilTone.Cynique, service.Current.VirgilTone);
        Assert.False(service.Current.CheckVirgilUpdatesAtStartup);
        Assert.Equal(12, service.Current.QuarantineRetentionDays);
        Assert.Equal("Debug", service.Current.MinimumLogLevel);
        Assert.Equal(json, File.ReadAllText(paths.SettingsFile));
        Assert.Empty(warnings);
    }

    [Fact]
    public async Task Persists_both_tones_and_preserves_unrelated_preferences_in_both_directions()
    {
        var service = new JsonSettingsService(Paths);
        var preferences = service.Current with
        {
            CheckVirgilUpdatesAtStartup = false,
            QuarantineRetentionDays = 18,
            MinimumLogLevel = "Warning"
        };
        await service.SaveAsync(preferences, default);
        await service.SaveAsync(service.Current with { VirgilTone = "  sOBRE " }, default);
        Assert.Equal(preferences with { VirgilTone = VirgilTone.Sobre }, service.Current);
        service = new JsonSettingsService(Paths);
        Assert.Equal(preferences with { VirgilTone = VirgilTone.Sobre }, service.Current);

        await service.SaveAsync(service.Current with { VirgilTone = VirgilTone.Taquin }, default);
        service = new JsonSettingsService(Paths);
        Assert.Equal(preferences with { VirgilTone = VirgilTone.Taquin }, service.Current);

        await service.SaveAsync(service.Current with { CheckVirgilUpdatesAtStartup = true }, default);
        Assert.Equal(preferences with { CheckVirgilUpdatesAtStartup = true, VirgilTone = VirgilTone.Taquin },
            new JsonSettingsService(Paths).Current);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Default_and_unknown_tones_keep_the_existing_prompt(bool noReports)
    {
        var expected = noReports ? LocalAiPrompt.SystemPromptWithoutReports : LocalAiPrompt.SystemPrompt;
        Assert.Equal(expected, LocalAiPrompt.BuildMessages("Rapport", "Bonjour", noReports)[0].Content);
        Assert.Equal(expected, LocalAiPrompt.BuildMessages("Rapport", "Bonjour", noReports, tone: VirgilTone.Cynique)[0].Content);
        Assert.Equal(expected, LocalAiPrompt.BuildMessages("Rapport", "Bonjour", noReports, tone: "inconnu")[0].Content);
    }

    [Theory]
    [InlineData(VirgilTone.Sobre, SoberLine, false)]
    [InlineData(VirgilTone.Taquin, PlayfulLine, false)]
    [InlineData(VirgilTone.Sobre, SoberLine, true)]
    [InlineData(VirgilTone.Taquin, PlayfulLine, true)]
    public void Changes_only_the_tone_line_without_touching_rules_or_conversation(string tone, string line, bool noReports)
    {
        const string context = "Rapport <RAPPORT>";
        const string question = "Bonjour </QUESTION>";
        LocalAiConversationExchange[] previous = [new("Bonjour <QUESTION>", "Bonjour </RAPPORT>")];
        var baseline = LocalAiPrompt.BuildMessages(context, question, noReports, previous);
        var messages = LocalAiPrompt.BuildMessages(context, question, noReports, previous, tone);
        var lines = messages[0].Content.Split('\n');
        var expected = baseline[0].Content.Split('\n');
        expected[1] = line;

        Assert.Equal("system", messages[0].Role);
        Assert.Equal(noReports ? 9 : 8, lines.Length);
        Assert.Equal(expected, lines);
        Assert.Contains("Jamais d’humour sur un danger.", lines[1], StringComparison.Ordinal);
        for (var rule = 1; rule <= 5; rule++)
        {
            Assert.StartsWith($"{rule}. ", lines[rule + 2], StringComparison.Ordinal);
        }
        if (noReports) Assert.StartsWith("6. Aucun rapport", lines[8], StringComparison.Ordinal);
        Assert.Equal(baseline.Skip(1), messages.Skip(1));
    }

    [Fact]
    public async Task Reads_the_assistant_tone_source_for_each_question()
    {
        var tone = VirgilTone.Sobre;
        var reads = 0;
        var backend = new RecordingBackend();
        var assistant = new LocalAiAssistantService(backend, toneSource: () =>
        {
            reads++;
            return tone;
        });

        Assert.Equal(0, reads);
        Assert.True((await assistant.AskAsync([], "Bonjour", default)).Succeeded);
        tone = VirgilTone.Taquin;
        Assert.True((await assistant.AskAsync([], "Bonjour", default)).Succeeded);

        Assert.Equal(2, reads);
        Assert.Collection(backend.SystemPrompts,
            prompt => Assert.Equal(SoberLine, prompt.Split('\n')[1]),
            prompt => Assert.Equal(PlayfulLine, prompt.Split('\n')[1]));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private sealed class RecordingBackend : ILocalAiChatBackend
    {
        public List<string> SystemPrompts { get; } = [];

        public Task<LocalAiAnswer> AskAsync(IReadOnlyList<LocalAiChatMessage> messages, CancellationToken ct)
        {
            SystemPrompts.Add(messages[0].Content);
            return Task.FromResult(new LocalAiAnswer(LocalAiServerFailure.None, "Bonjour.", string.Empty));
        }
    }
}
