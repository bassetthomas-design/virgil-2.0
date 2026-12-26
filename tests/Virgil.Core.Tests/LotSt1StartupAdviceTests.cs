using Virgil.Core.Startup;
using Xunit;
using static Virgil.Core.Startup.StartupImpactEstimate;
using static Virgil.Core.Startup.StartupRecommendation;

namespace Virgil.Tests;

public sealed class LotSt1StartupAdviceTests
{
    private const string MicrosoftTask = "Tâche planifiée Microsoft : à conserver.";
    private const string Security = "Protection ou sécurité : ne pas désactiver sans raison claire.";
    private const string Vpn = "VPN : la connexion protégée peut en dépendre.";
    private const string Hardware = "Peut gérer un pilote ou un périphérique.";
    private const string Manufacturer = "Outil du constructeur : peut gérer un périphérique ou un réglage du PC.";
    private const string CloudSync = "Synchronisation cloud : à conserver si la synchronisation vous sert.";
    private const string Windows = "Composant Windows ou système : à conserver.";
    private const string Updates = "Mise à jour automatique : désactivation possible, les mises à jour restent manuelles.";
    private const string Convenience = "Application de confort : elle reste disponible si vous l’ouvrez vous-même.";
    private const string Unrecognized = "Entrée non reconnue : à vérifier avant toute modification.";
    private static readonly string[] Forbidden = ["inutile", "dangereux", "virus", "supprimer"];

    private static readonly StartupItem Example = new("Exemple", "Run", "exemple.exe", "Activé",
        "Éditeur inconnu", "Non vérifiée", "Impact au démarrage non mesuré");

    [Theory]
    [InlineData("Windows Defender", Sensitive, Unknown, Security)]
    [InlineData("SecurityHealth", Sensitive, Unknown, Security)]
    [InlineData("Windows Defender Updater", Sensitive, Unknown, Security)]
    [InlineData("NordVPN", Sensitive, Unknown, Vpn)]
    [InlineData("Bureau (VPN)", Sensitive, Unknown, Vpn)]
    [InlineData("NVIDIA", Sensitive, Unknown, Hardware)]
    [InlineData("Realtek", Sensitive, Unknown, Hardware)]
    [InlineData("AMD Software", Sensitive, Unknown, Hardware)]
    [InlineData("Lenovo Vantage", Sensitive, Unknown, Manufacturer)]
    [InlineData("hphoto (HP)", Sensitive, Unknown, Manufacturer)]
    [InlineData("OneDrive Updater", Sensitive, Unknown, CloudSync)]
    [InlineData("ctfmon.exe", Keep, Unknown, Windows)]
    [InlineData("Steam Update", DisablePossible, Low, Updates)]
    [InlineData("GoogleUpdate", DisablePossible, Low, Updates)]
    [InlineData("Adobe Updater", DisablePossible, Low, Updates)]
    [InlineData("Steam", DisablePossible, Medium, Convenience)]
    [InlineData("STEAM", DisablePossible, Medium, Convenience)]
    [InlineData("Discord", DisablePossible, Medium, Convenience)]
    [InlineData("Spotify", DisablePossible, Medium, Convenience)]
    [InlineData("Microsoft Teams", DisablePossible, Medium, Convenience)]
    [InlineData("EA App", DisablePossible, Medium, Convenience)]
    [InlineData("Exemple", Review, Unknown, Unrecognized)]
    [InlineData("hphoto", Review, Unknown, Unrecognized)]
    [InlineData("HP2", Review, Unknown, Unrecognized)]
    [InlineData("localvpnclient", Review, Unknown, Unrecognized)]
    [InlineData("EA Apple", Review, Unknown, Unrecognized)]
    public void Classifies_startup_names(string name, StartupRecommendation recommendation,
        StartupImpactEstimate impact, string reason) => AssertAdvice(Example with { Name = name }, recommendation, impact, reason);

    [Theory]
    [InlineData(@"\Microsoft\Windows\X\", Keep, MicrosoftTask)]
    [InlineData(@"\mIcRoSoFt\Office\", Keep, MicrosoftTask)]
    [InlineData(@"\MicrosoftOther\", Sensitive, Security)]
    public void Microsoft_task_folder_takes_priority(string folder, StartupRecommendation recommendation, string reason) =>
        AssertAdvice(Example with { Name = "Defender Updater", TaskFolder = folder }, recommendation, Unknown, reason);

    [Theory]
    [InlineData(@"C:\Windows\System32\example.exe", "Éditeur inconnu", Keep, Unknown, Windows)]
    [InlineData(@"C:\WINDOWS\SysWOW64\example.exe", "Éditeur inconnu", Keep, Unknown, Windows)]
    [InlineData(@"C:\Windows\SystemApps\example.exe", "Éditeur inconnu", Keep, Unknown, Windows)]
    [InlineData(@"C:\Windows\Apps\example.exe", "MICROSOFT Corporation", Keep, Unknown, Windows)]
    [InlineData(@"C:\Windows\Apps\example.exe", "Éditeur inconnu", Review, Unknown, Unrecognized)]
    [InlineData(@"C:\Apps\Teams.exe", "Microsoft Corporation", DisablePossible, Medium, Convenience)]
    [InlineData(@"C:\Apps\OneDrive.exe", "Microsoft Corporation", Sensitive, Unknown, CloudSync)]
    public void Identifies_windows_components_from_path_and_publisher(string path, string publisher,
        StartupRecommendation recommendation, StartupImpactEstimate impact, string reason) =>
        AssertAdvice(Example with { Path = path, Publisher = publisher }, recommendation, impact, reason);

    [Fact]
    public void Reads_the_raw_run_command_and_other_inventory_fields()
    {
        AssertAdvice(Example with { Path = "\"C:\\Program Files\\Google\\GoogleUpdate.exe\" /background" },
            DisablePossible, Low, Updates);
        AssertAdvice(Example with { Publisher = "ESET, LLC" }, Sensitive, Unknown, Security);
        AssertAdvice(Example with { Source = "(ELAN)" }, Sensitive, Unknown, Hardware);
    }

    [Fact]
    public void Empty_fields_state_and_unverified_metadata_do_not_change_advice()
    {
        var empty = new StartupItem("", "", "", "", "", "", "", TaskFolder: "");
        AssertAdvice(empty, Review, Unknown, Unrecognized);
        var steam = Example with { Name = "Steam" };
        var advice = StartupAdviceClassifier.Classify(steam);
        Assert.Equal(advice, StartupAdviceClassifier.Classify(steam with { State = "Désactivé", Signature = "Vérifiée" }));
    }

    private static void AssertAdvice(StartupItem item, StartupRecommendation recommendation, StartupImpactEstimate impact, string reason)
    {
        var advice = StartupAdviceClassifier.Classify(item);
        Assert.Equal(recommendation, advice.Recommendation);
        Assert.Equal(impact, advice.Impact);
        Assert.Equal(reason, advice.Reason);
        Assert.Equal(recommendation switch
        {
            Keep => "À conserver",
            Sensitive => "Sensible",
            DisablePossible => "Désactivation possible",
            Review => "À vérifier",
            _ => throw new ArgumentOutOfRangeException(nameof(recommendation))
        }, advice.RecommendationText);
        Assert.Equal(impact switch
        {
            Low => "Faible",
            Medium => "Moyen",
            Unknown => "Inconnu",
            _ => throw new ArgumentOutOfRangeException(nameof(impact))
        }, advice.ImpactText);
        Assert.NotEqual("Élevé", advice.ImpactText);
        var text = string.Join(' ', advice.RecommendationText, advice.Reason, advice.ImpactText);
        Assert.All(Forbidden, word => Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(advice, StartupAdviceClassifier.Classify(item));
    }
}
