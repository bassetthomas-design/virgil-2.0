using System.Text;
using System.Text.RegularExpressions;
using Virgil.Contracts;

namespace Virgil.Core.Updates;

public static class ManualUpdateSummary
{
    private const string OtherSoftware = "Autres logiciels";
    private const string OtherDrivers = "Autres fabricants";
    private const string Defender = "Microsoft Defender";
    private const string Windows = "Windows Update";
    private const string Store = "Microsoft Store";
    private const string Reboot = "Redémarrage de Windows";
    private static readonly Regex TechnicalTokens = new(
        @"(?:https?://|www\.|winget/|WU:|WinGet:|SteamGame:)\S+|\{?[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}\}?(?::\d+)?|\b(?:0x[0-9a-f]+|KB\d+|oem\d+\.inf)\b|\b[vV]?\d+(?:\.\d+)+(?:[-+][\w.-]+)?\b|\b(?:[a-z][\w-]*\.){2,}[a-z][\w-]*\b|\(portée inconnue\)|→",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SavedStatus = new(
        @" : (à jour selon Steam|à jour|mis à jour|Terminée|en erreur|en échec|reste à installer|reste à vérifier|bloquée|non lancée|Source indisponible|indisponible|non pris en charge automatiquement|vérification partielle|à vérifier|redémarrage nécessaire|redémarrage requis|non sélectionné|information|sautée)(?= — | ; |$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string ShortName(string title)
    {
        if (IsDriverLine(title)) return DriverProvider(title);
        var name = TechnicalTokens.Replace(title.Split(['•', '—', '\r', '\n'], 2)[0], "");
        name = Regex.Replace(name, @"\s+", " ").Trim(' ', '-', ':', '(', ')', '[', ']', ',');
        if (name.Length <= 40) return name;
        var boundary = name.LastIndexOf(' ', 40);
        return (boundary > 0 ? name[..boundary] : name[..40]).TrimEnd();
    }

    public static string[] GroupDrivers(IEnumerable<string> lines) =>
        lines.Where(line => !IsFirmware(line) && !IsProviderHeading(line))
            .Select(DriverProvider).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(provider => $"Pilotes {provider} — information").ToArray();

    public static IReadOnlyList<string> BuildRemaining(UpdateSequenceResult result,
        IReadOnlyList<UpdateSourceVerification> checks, UpdateScanReport? applications,
        IEnumerable<UpdateSequenceStep> unselected, bool rebootRequired,
        IEnumerable<UpdateSequenceStep>? selected = null)
    {
        var lines = new Dictionary<string, (int Order, int Priority, string Line)>(StringComparer.OrdinalIgnoreCase);
        var defenderCurrent = checks.Any(check => check.Component == UpdateComponent.Defender && check.IsCurrent);
        var outcomes = result.Steps.Select(outcome => (outcome.Step.Component, outcome.Step.Id)).ToHashSet();
        void Add(string name, string indication, int order, int priority = 1, string? label = null)
        {
            if (name.Length > 0 && (!lines.TryGetValue(name, out var previous) || previous.Priority < priority))
                lines[name] = (order, priority, $"{label ?? name} — {indication}");
        }

        void AddStep(UpdateSequenceStep step, string status)
        {
            if (IsFirmware(step.Title) || IsProviderHeading(step.Title) || step.Id is "inventory" or "store-current"
                or "wu-empty" or "wu-reboot" or "defender-versions" or "launchers") return;
            var title = step.Application?.Name ?? step.Title;
            switch (step.Component)
            {
                case UpdateComponent.Winget when step.IsInformational && step.Application?.Status != UpdateItemStatus.InformationOnly:
                    Add(OtherSoftware, "à vérifier manuellement", 0);
                    break;
                case UpdateComponent.Winget:
                    var name = ShortName(title);
                    var launcher = LauncherCatalog.Detect([name]).FirstOrDefault();
                    if (launcher is not null) Add(launcher, $"à faire dans {launcher}", 2);
                    else Add(name, status, 0, status == "en échec" ? 3 : status is "bloquée" or "non lancée" ? 2 : 1);
                    break;
                case UpdateComponent.OutsideWinget:
                    Add(OtherSoftware, "à vérifier manuellement", 0);
                    break;
                case UpdateComponent.Store:
                    var partial = status.Equals(StoreUpdateService.PartialStatus, StringComparison.OrdinalIgnoreCase);
                    Add(Store, partial ? "à vérifier" : "à faire dans le Microsoft Store", 1, partial ? 1 : 2);
                    break;
                case UpdateComponent.Launcher:
                    var launcherName = step.Id.StartsWith("SteamGame:", StringComparison.OrdinalIgnoreCase) ? "Steam" : ShortName(step.Title);
                    Add(launcherName, $"à faire dans {launcherName}", 2);
                    break;
                case UpdateComponent.Defender when !defenderCurrent || ShortStatus(status) is ("en échec" or "bloquée"):
                    Add(Defender, "à vérifier", 3);
                    break;
                case UpdateComponent.Windows or UpdateComponent.MicrosoftUpdate or UpdateComponent.WindowsFeatureUpgrade:
                    Add(Windows, "à faire dans Windows Update", 4);
                    break;
                case UpdateComponent.Driver:
                    var provider = DriverProvider(title + " " + step.Application?.Publisher);
                    var information = step.IsInformational && status is ("information" or DriverCardSummary.Unsupported);
                    Add(provider, information ? "à vérifier chez le fabricant" : "à vérifier", 5,
                        information ? 1 : 2, information ? $"Pilotes {provider}" : null);
                    break;
            }
        }

        foreach (var outcome in result.Steps)
        {
            if (IsCurrent(outcome.VerifiedStatus) || (outcome.Succeeded && !outcome.WasSkipped && !outcome.WasUnavailable
                && outcome.VerifiedStatus is null)) continue;
            var status = outcome.VerifiedStatus ?? (outcome.WasUnavailable ? "à vérifier"
                : outcome.WasSkipped || outcome.Message.StartsWith("Non lancée", StringComparison.OrdinalIgnoreCase) ? "non lancée"
                : outcome.Step.IsInformational ? "information" : "en échec");
            if (outcome.Step.IsInformational && outcome.Step.Component == UpdateComponent.Driver
                && outcome.VerifiedStatus is null) status = "information";
            if (outcome.Step.Id == StoreUpdateService.PartialStepId) status = StoreUpdateService.PartialStatus;
            AddStep(outcome.Step, UpdateSequenceService.IsSafetyBlocked(outcome) ? "bloquée" : ShortStatus(status));
        }

        foreach (var step in unselected.Where(step => !outcomes.Contains((step.Component, step.Id))))
        {
            if (step.Id is "software" or "drivers" or "windows-feature-upgrade" or "microsoft-update") continue;
            var status = step.Id == "store" && step.Title == "Store : contrôle limité au compte"
                ? StoreUpdateService.PartialStatus : step.IsInformational ? "information" : "non sélectionné";
            AddStep(step, status);
        }
        foreach (var step in selected ?? [])
        {
            if (!step.IsInformational && !outcomes.Contains((step.Component, step.Id))
                && !(step.Id == "drivers" && result.Steps.Any(outcome => outcome.Step.Component == UpdateComponent.Driver
                    && outcome.Step.Id.StartsWith("WU:", StringComparison.OrdinalIgnoreCase))))
                AddStep(step, "non lancée");
        }
        foreach (var app in applications?.Items ?? [])
        {
            if (app.Status is not (UpdateItemStatus.Available or UpdateItemStatus.InformationOnly)
                || app.Source == UpdateSource.FirmwareInformation || IsFirmware(app.Name)) continue;
            var component = DriverOfficialPackageCatalog.IsDriverPackage(app) ? UpdateComponent.Driver
                : app.Source switch
                {
                    UpdateSource.MicrosoftStore => UpdateComponent.Store,
                    UpdateSource.WindowsUpdate => UpdateComponent.Windows,
                    _ => UpdateComponent.Winget
                };
            AddStep(new(app.Id, app.Name, component, app) { InformationOnly = app.Status == UpdateItemStatus.InformationOnly },
                app.Status == UpdateItemStatus.Available ? "à vérifier" : "information");
        }
        if (result.UnsupportedApplications.Count > 0 || applications is not null
            && (!applications.Winget.IsAvailable || applications.Errors.Count > 0))
            Add(OtherSoftware, "à vérifier manuellement", 0);

        foreach (var check in checks.Where(check => !check.IsCurrent
            && (check.Status != "redémarrage nécessaire" || check.HasRemaining == true)))
        {
            switch (check.Component)
            {
                case UpdateComponent.Store:
                    AddStep(new("store", Store, check.Component), check.Status);
                    break;
                case UpdateComponent.Defender:
                case UpdateComponent.Windows:
                case UpdateComponent.MicrosoftUpdate:
                case UpdateComponent.WindowsFeatureUpgrade:
                    AddStep(new("", "", check.Component), check.Status);
                    break;
                case UpdateComponent.Driver:
                    foreach (var item in check.DriverItems.Where(item => !IsCurrent(item.Status)))
                        AddStep(new(item.Identity, item.Title, check.Component), item.Status);
                    if (check.DriverItems.Count == 0 && !lines.Values.Any(line => line.Order == 5)
                        && check.Status != DriverCardSummary.Unsupported)
                        Add(OtherDrivers, "à vérifier", 5);
                    break;
                case UpdateComponent.Winget when check.Status is "indisponible" or "en erreur":
                    if (applications is null || !applications.Winget.IsAvailable || applications.Errors.Count > 0)
                        Add(OtherSoftware, "à vérifier manuellement", 0);
                    break;
            }
        }
        if (rebootRequired || result.RebootRequired || checks.Any(check => check.Status == "redémarrage nécessaire"))
            Add(Reboot, "à faire vous-même", 6);
        return lines.OrderBy(entry => entry.Value.Order).ThenByDescending(entry => entry.Key == "Steam")
            .Select(entry => entry.Value.Line).ToArray();
    }

    public static string ShortConclusion(string conclusion) =>
        conclusion.StartsWith("Contrôle final effectué :", StringComparison.Ordinal) ? "Contrôle final effectué."
        : conclusion.StartsWith("Séquence terminée.", StringComparison.Ordinal) ? "Séquence terminée."
        : TechnicalTokens.Replace(conclusion.Split(['\r', '\n'], 2)[0], "").Trim();

    public static string ShortReport(string conclusion, IEnumerable<string> lines) =>
        string.Join("\n", lines.Prepend(ShortConclusion(conclusion)).Distinct(StringComparer.OrdinalIgnoreCase));

    public static IEnumerable<(string Title, string Name, string Status)> ReadReportLines(string details)
    {
        var drivers = false;
        foreach (var raw in details.ReplaceLineEndings("\n").Split('\n').Skip(1))
        {
            if (raw is "Pilotes" or "Applications" or "Microsoft Store" or "Microsoft Defender" or "Microsoft Update"
                or "Windows Update : logiciels" or "Nouvelle version de Windows" or "Lanceurs" or "Restauration"
                or "Sonde de redémarrage" or "Non pris en charge automatiquement")
                drivers = raw == "Pilotes";
            if (raw == "Non pris en charge automatiquement")
                yield return (raw, OtherSoftware, "à vérifier manuellement");
            var status = SavedStatus.Match(raw);
            if (!status.Success) continue;
            var title = raw[..status.Index].TrimStart('•', ' ');
            var value = status.Groups[1].Value;
            var name = ReportName(title, drivers && raw.StartsWith("• ", StringComparison.Ordinal));
            if (title.StartsWith("Applications • ", StringComparison.Ordinal) || title.StartsWith("Lanceurs • ", StringComparison.Ordinal))
                name = ReportName(title[(title.IndexOf('•') + 1)..].TrimStart());
            if (name.Length > 0) yield return (title, name, ReportStatus(name, value));
        }
    }

    public static string ReportName(string title, bool driver = false)
    {
        if (IsFirmware(title) || IsProviderHeading(title) || title is "Pilotes" or "Lanceurs"
            || title.StartsWith("Point de restauration", StringComparison.OrdinalIgnoreCase)
            || title.StartsWith("Contrôle final", StringComparison.OrdinalIgnoreCase)
            || title.StartsWith("Defender : versions", StringComparison.OrdinalIgnoreCase)
            || title.StartsWith("Sonde de redémarrage", StringComparison.OrdinalIgnoreCase)
            || title.StartsWith("Vérifier le redémarrage", StringComparison.OrdinalIgnoreCase)
            || title.StartsWith("Redémarrage nécessaire", StringComparison.OrdinalIgnoreCase)) return "";
        if (driver || IsDriverLine(title)) return "Pilotes " + DriverProvider(title);
        if (IsDefenderDefinition(title)) return Defender;
        if (Contains(title, Store) || title.StartsWith("Store :", StringComparison.OrdinalIgnoreCase)) return Store;
        if (title.StartsWith(Windows, StringComparison.OrdinalIgnoreCase)
            || title.StartsWith("Microsoft Update", StringComparison.OrdinalIgnoreCase)
            || title.StartsWith("Enregistrer Microsoft Update", StringComparison.OrdinalIgnoreCase)
            || title.StartsWith("Nouvelle version de Windows", StringComparison.OrdinalIgnoreCase)) return Windows;
        if (Contains(title, Defender) || title.StartsWith("Defender", StringComparison.OrdinalIgnoreCase)) return Defender;
        return ShortName(title.Split(" : ", 2, StringSplitOptions.None)[0]);
    }

    public static string ReportStatus(string name, string status) => status.ToLowerInvariant() switch
    {
        DriverCardSummary.Unsupported when name.StartsWith("Pilotes ", StringComparison.Ordinal) => "information",
        "à jour" or "mis à jour" or "à jour selon Steam" => "à jour",
        "reste à installer" => "reste à installer",
        _ => ShortStatus(status)
    };

    public static int ReportStatusPriority(string status) => status switch
    {
        "en échec" => 11,
        "bloquée" => 10,
        "non lancée" => 9,
        "reste à installer" => 8,
        "non sélectionné" => 7,
        "à vérifier" => 6,
        "à vérifier manuellement" => 5,
        StoreUpdateService.PartialStatus => 4,
        DriverCardSummary.Unsupported => 3,
        "information" => 2,
        "à jour" or "Terminée" => 1,
        _ => 0
    };

    public static bool IsDefenderDefinition(string title) =>
        Contains(title, "Microsoft Defender Antivirus")
        && (Contains(title, "KB2267602") || Contains(title, "mise à jour de la sélection disjointe")
            || Contains(title, "Security Intelligence Update") || Contains(title, "Definition Update")
            || Contains(title, "mise à jour des définitions") || Contains(title, "renseignement de sécurité")
            || Contains(title, "renseignements de sécurité"));

    public static string RepairTitle(string title)
    {
        if (!LooksMisdecoded(title)) return title;
        var codePage = CodePagesEncodingProvider.Instance.GetEncoding(1252,
            EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        if (codePage is null) return title;
        var utf8 = new UTF8Encoding(false, true);
        string Decode(string text)
        {
            try { return utf8.GetString(codePage.GetBytes(text)); }
            catch (ArgumentException) { return text; }
        }

        var repaired = Decode(title);
        if (repaired == title)
            repaired = Regex.Replace(title, @"Ã.|â€.", match => Decode(match.Value));
        return LooksMisdecoded(repaired) ? title : repaired;
    }

    private static bool LooksMisdecoded(string title) => title.Contains("Ã", StringComparison.Ordinal)
        || title.Contains("â€", StringComparison.Ordinal);
    private static bool Contains(string text, string value) => text.Contains(value, StringComparison.OrdinalIgnoreCase);
    private static bool IsCurrent(string? status) => status is "à jour" or "mis à jour" or "Terminée" or "à jour selon Steam" or "version confirmée";
    private static bool IsFirmware(string title) => Regex.IsMatch(title,
        @"\b(?:bios|firmware|uefi|microprogramme|micrologiciel)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static bool IsProviderHeading(string title) => Contains(title, "Fournisseurs détectés");
    private static bool IsDriverLine(string title) => Regex.IsMatch(title,
        @"\b(?:pilotes?|drivers?|chipset|oem\d+\.inf)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static string DriverProvider(string title)
    {
        var text = TechnicalTokens.Replace(title.Split(" — ", 2, StringSplitOptions.None)[0], "");
        return DriverOfficialPackageCatalog.Provider(text) switch
        {
            "NVIDIA" => "NVIDIA",
            "Intel" => "Intel",
            "AMD" => "AMD",
            _ when Contains(text, "Realtek") => "Realtek",
            _ when Contains(text, "MSI") || Contains(text, "Micro-Star") => "MSI",
            _ => OtherDrivers
        };
    }

    private static string ShortStatus(string status) => status.ToLowerInvariant() switch
    {
        "en erreur" or "en échec" => "en échec",
        "bloquée" => "bloquée",
        "non lancée" or "sautée" => "non lancée",
        "information" => "information",
        "terminée" => "Terminée",
        "non sélectionné" => "non sélectionné",
        StoreUpdateService.PartialStatus => StoreUpdateService.PartialStatus,
        DriverCardSummary.Unsupported => DriverCardSummary.Unsupported,
        _ => "à vérifier"
    };
}
