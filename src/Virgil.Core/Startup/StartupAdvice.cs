using static Virgil.Core.Startup.StartupImpactEstimate;
using static Virgil.Core.Startup.StartupRecommendation;

namespace Virgil.Core.Startup;

public enum StartupRecommendation { Keep, Sensitive, DisablePossible, Review }
public enum StartupImpactEstimate { Low, Medium, High, Unknown }

public sealed record StartupAdvice(StartupRecommendation Recommendation, string RecommendationText,
    string Reason, StartupImpactEstimate Impact, string ImpactText);

public static class StartupAdviceClassifier
{
    private const StringComparison Comparison = StringComparison.OrdinalIgnoreCase;

    private static readonly string[] Security =
    [
        "defender", "securityhealth", "msmpeng", "antivirus", "antimalware", "malwarebytes", "avg", "avast",
        "avira", "bitdefender", "kaspersky", "eset", "norton", "mcafee", "sophos", "crowdstrike", "sentinelone",
        "f-secure", "trend micro"
    ];

    private static readonly string[] Vpn = ["vpn", "wireguard", "openvpn", "anyconnect", "globalprotect", "nordvpn"];

    private static readonly string[] Hardware =
    [
        "nvidia", "radeon", "amd ", "igfx", "intel graphics", "realtek", "synaptics", "elan", "touchpad",
        "logitech", "logi options", "razer", "corsair", "steelseries", "nahimic", "dolby", "waves"
    ];

    private static readonly string[] Manufacturers =
        ["dell", "hp", "lenovo", "vantage", "asus", "armoury", "armory", "acer", "msi", "samsung"];

    private static readonly string[] CloudSync =
        ["onedrive", "dropbox", "google drive", "googledrive", "icloud", "megasync"];

    private static readonly string[] Updates = ["updater", "update"];

    private static readonly string[] ConvenienceApps =
    [
        "steam", "epicgames", "epic games", "ea app", "eadesktop", "ubisoft", "uplay", "battle.net", "battlenet",
        "gog galaxy", "discord", "skype", "teams", "slack", "spotify", "telegram", "whatsapp", "zoom"
    ];

    public static StartupAdvice Classify(StartupItem item)
    {
        if (item.TaskFolder?.StartsWith(@"\Microsoft\", Comparison) == true)
            return Advice(Keep, Unknown, "Tâche planifiée Microsoft : à conserver.");

        var text = string.Join('\n', item.Name, item.Path, item.Publisher, item.Source);
        if (ContainsAny(text, Security))
            return Advice(Sensitive, Unknown, "Protection ou sécurité : ne pas désactiver sans raison claire.");
        if (ContainsAny(text, Vpn))
            return Advice(Sensitive, Unknown, "VPN : la connexion protégée peut en dépendre.");
        if (ContainsAny(text, Hardware))
            return Advice(Sensitive, Unknown, "Peut gérer un pilote ou un périphérique.");
        if (ContainsAny(text, Manufacturers))
            return Advice(Sensitive, Unknown, "Outil du constructeur : peut gérer un périphérique ou un réglage du PC.");
        if (ContainsAny(text, CloudSync))
            return Advice(Sensitive, Unknown, "Synchronisation cloud : à conserver si la synchronisation vous sert.");
        if (IsWindowsComponent(item, text))
            return Advice(Keep, Unknown, "Composant Windows ou système : à conserver.");
        if (ContainsAny(text, Updates))
            return Advice(DisablePossible, Low, "Mise à jour automatique : désactivation possible, les mises à jour restent manuelles.");
        if (ContainsAny(text, ConvenienceApps))
            return Advice(DisablePossible, Medium, "Application de confort : elle reste disponible si vous l’ouvrez vous-même.");

        return Advice(Review, Unknown, "Entrée non reconnue : à vérifier avant toute modification.");
    }

    private static bool IsWindowsComponent(StartupItem item, string text)
    {
        var path = item.Path ?? string.Empty;
        return (item.Publisher?.Contains("microsoft", Comparison) == true && path.Contains(@"\windows\", Comparison))
            || path.Contains(@"\windows\system32\", Comparison)
            || path.Contains(@"\windows\syswow64\", Comparison)
            || path.Contains(@"\windows\systemapps\", Comparison)
            || text.Contains("ctfmon", Comparison);
    }

    private static bool ContainsAny(string text, string[] keywords) => keywords.Any(keyword => ContainsKeyword(text, keyword));

    private static bool ContainsKeyword(string text, string keyword)
    {
        if (keyword.Length > 4 && keyword != "ea app")
            return text.Contains(keyword, Comparison);

        // The literal trailing space in "amd " already supplies the right word boundary.
        var wordLength = keyword.TrimEnd().Length;
        var start = 0;
        while ((start = text.IndexOf(keyword, start, Comparison)) >= 0)
        {
            var end = start + wordLength;
            if ((start == 0 || !char.IsLetterOrDigit(text[start - 1]))
                && (end == text.Length || !char.IsLetterOrDigit(text[end])))
                return true;
            start++;
        }

        return false;
    }

    private static StartupAdvice Advice(StartupRecommendation recommendation, StartupImpactEstimate impact, string reason) =>
        new(recommendation, recommendation switch
        {
            Keep => "À conserver",
            Sensitive => "Sensible",
            DisablePossible => "Désactivation possible",
            _ => "À vérifier"
        }, reason, impact, impact switch
        {
            Low => "Faible",
            Medium => "Moyen",
            High => "Élevé",
            _ => "Inconnu"
        });
}
