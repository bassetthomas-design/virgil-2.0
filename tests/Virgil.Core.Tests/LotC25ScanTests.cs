using System.Reflection;
using System.Text.RegularExpressions;
using Virgil.Contracts;
using Virgil.Core.Processes;
using Virgil.Core.Resources;
using Virgil.Core.Scanning;
using Virgil.Core.Updates;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC25ScanTests
{
    private static readonly string[] ExpectedAdvice =
    [
        "Relancez le scan. Si le message revient, les résultats affichés restent valables.",
        "Rien à faire pour l'instant : ne désinstallez pas ces applications si vous ne savez pas à quoi elles servent. Vous pouvez les voir dans Applications.",
        "Dans Ressources, fermez les programmes qui utilisent le plus le processeur si vous ne vous en servez pas. Si cela se répète, redémarrez le PC.",
        "Rien à faire pour l'instant : le processeur était chargé pendant une mesure courte, ce qui arrive souvent quand un programme travaille. Si le PC rame, regardez dans Ressources quel programme l'occupe.",
        "Dans Ressources, fermez les programmes qui utilisent beaucoup de mémoire si vous ne vous en servez pas. Si cela se répète, redémarrez le PC.",
        "Rien à faire pour l'instant : la mémoire est bien utilisée, c'est normal.",
        "Dans Ressources, regardez les programmes signalés : si ce sont des jeux ou des logiciels que vous utilisez, c'est normal ; sinon, fermez-les. Virgil ne ferme rien tout seul.",
        "Un programme utilise beaucoup de mémoire. Dans Ressources, regardez lequel : si c'est un jeu ou un logiciel que vous utilisez, c'est normal ; sinon, fermez-le.",
        "Ouvrez Nettoyage et lancez le nettoyage sans risque. Si cela ne suffit pas, désinstallez les applications que vous n'utilisez plus (écran Applications).",
        "Ce disque est presque plein : déplacez vos gros fichiers (vidéos, jeux) sur un autre disque ou un disque externe, ou supprimez ceux dont vous n'avez plus besoin.",
        "Si Internet ne marche pas, vérifiez le Wi-Fi ou le câble, puis ouvrez Réseau. Si tout marche, rien à faire.",
        "Ouvrez Nettoyage, vérifiez les zones proposées et lancez le nettoyage sans risque.",
        "Dans Mises à jour, cochez les applications voulues puis lancez la mise à jour.",
        "Dans Mises à jour, lisez le détail des mises à jour sensibles avant de les installer.",
        "Ouvrez Réparation pour voir les réparations proposées ; rien ne se lance sans votre confirmation.",
        "Si le PC rame ou plante, redémarrez-le. Sinon, rien à faire.",
        "Redémarrez votre PC : il est allumé depuis plus d'une semaine.",
        "Redémarrez votre PC pour terminer une mise à jour Windows.",
        "Rien à faire pour l'instant, sauf si un périphérique ne marche pas : ouvrez alors Windows Update (Paramètres > Windows Update > Options avancées > Mises à jour facultatives).",
        "Pour la carte graphique, si vous voulez la toute dernière version, utilisez l'outil officiel du fabricant (NVIDIA, AMD ou Intel).",
        "WinGet absent ou inaccessible : installez ou mettez à jour App Installer (Programme d'installation d'application) depuis le Microsoft Store.",
        "Rien à faire pour l'instant : ces composants (pilotes, sécurité, système) sont protégés et Virgil bloque leur désinstallation.",
        "Si vous manquez de place, regardez ces grosses applications et désinstallez celles que vous n'utilisez plus.",
        "Si vous voulez faire de la place, désinstallez les applications que vous n'utilisez plus, une par une.",
        "Avant de désinstaller une application classée ATTENTION, lisez son détail : elle peut garder des profils, des projets ou des sauvegardes.",
        "Pour voir les mises à jour d'applications disponibles, lancez une analyse approfondie.",
        "Pour une détection des mises à jour plus fiable, installez le module WinGet proposé par Virgil.",
        "Windows Update propose des mises à jour : installez-les.",
        "Virgil n'a pas pu lire l'état de Windows Update : ouvrez Windows Update pour voir s'il reste des mises à jour."
    ];

    private static readonly string[] RemovedAdvice =
    [
        "Certaines données n'ont pas pu être lues. Le scan a conservé les résultats disponibles.",
        "Vérifier manuellement chaque application inconnue avant toute action.",
        "Examiner les principaux processus CPU dans le module Ressources. Aucune fermeture n'a été exécutée.",
        "Examiner les applications lourdes avant toute fermeture.",
        "Ouvrir le module Ressources pour vérifier chaque processus. Aucune action n'est exécutée depuis le scan.",
        "Mesure CPU instantanée : si elle reste élevée, identifier les applications actives les plus consommatrices.",
        "Comparer avec les processus actifs.",
        "Libérer de l'espace sur le disque système ou déplacer des données non essentielles.",
        "Surveiller l'espace disponible et archiver les données non essentielles.",
        "Vérifier la connexion réseau si une connectivité est attendue.",
        "Vérifier si cette consommation correspond à une application attendue.",
        "Vérifier les zones temporaires avant toute action de nettoyage.",
        "Un nettoyage pourra être envisagé après validation explicite.",
        "Valider chaque application individuellement dans le module Mises à jour.",
        "Consulter le détail avant toute installation.",
        "Ouvrir le module Interventions ciblées. Aucune action n'est exécutée depuis le rapport de scan.",
        "Composants sensibles à vérifier",
        "CPU élevé sur la durée : examiner les processus CPU principaux.",
        "CPU à surveiller : aucun pic isolé ne justifie une action automatique.",
        "RAM élevée : examiner les applications lourdes avant toute fermeture.",
        "RAM à surveiller : comparer avec les applications actuellement utilisées.",
        "Session Windows longue : envisager un redémarrage manuel si des ralentissements persistent.",
        "Session Windows active depuis plusieurs jours : surveiller la stabilité.",
        "Des processus lourds sont détectés. Aucune fermeture n'est automatique.",
        "WinGet absent ou inaccessible. Vérifier App Installer depuis Microsoft Store.",
        "Vérifier la sélection avant de lancer les mises à jour.",
        "Vérifier les composants sensibles avant exécution.",
        "Redémarrage en attente détecté : vérifier Windows Update.",
        "Consulter Windows Update pour les pilotes proposés par Microsoft.",
        "vérifier l'outil officiel du fabricant avant toute installation."
    ];

    [Fact]
    public void T1_Attention_has_a_distinct_overall_status()
    {
        Assert.Equal("Quelques points à regarder", ScanRules.OverallStatus([ScanSeverity.Healthy, ScanSeverity.Attention]));
        Assert.Equal("Intervention recommandée", ScanRules.OverallStatus([ScanSeverity.Warning]));
        Assert.Equal("Stable", ScanRules.OverallStatus([]));
    }

    [Fact]
    public void T2_Shared_advice_is_exact_distinct_and_actionable()
    {
        var values = typeof(ScanAdvice).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToArray();

        Assert.Equal(29, values.Length);
        Assert.Equal(29, values.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(ExpectedAdvice, values);
        Assert.All(values, AssertActionable);
    }

    [Fact]
    public void T3_Resource_recommendations_use_shared_advice()
    {
        var service = new ResourceRecommendationService();
        ResourceHealthLevel[] levels = [ResourceHealthLevel.Stable, ResourceHealthLevel.Watch,
            ResourceHealthLevel.InterventionRecommended, ResourceHealthLevel.Critical];
        ProcessResourceInfo[] heavy = [new() { Name = "Jeu", Status = ProcessResourceStatus.Heavy }];

        foreach (var cpu in levels)
        foreach (var memory in levels)
        foreach (var days in new[] { 1, 4, 8 })
        foreach (var processes in new[] { Array.Empty<ProcessResourceInfo>(), heavy })
        {
            Assert.All(service.BuildRecommendations(cpu, memory, TimeSpan.FromDays(days), processes), advice =>
            {
                Assert.Contains(advice, ExpectedAdvice);
                AssertActionable(advice);
            });
        }

        Assert.Equal([ScanAdvice.CpuBusy],
            service.BuildRecommendations(ResourceHealthLevel.Watch, ResourceHealthLevel.Stable, TimeSpan.FromDays(1), []));
        Assert.Equal([ScanAdvice.MemoryNormal],
            service.BuildRecommendations(ResourceHealthLevel.Stable, ResourceHealthLevel.Watch, TimeSpan.FromDays(1), []));
        Assert.Equal([ScanAdvice.CpuHigh, ScanAdvice.MemoryHigh, ScanAdvice.UptimeWeek, ScanAdvice.HeavyProcesses],
            service.BuildRecommendations(ResourceHealthLevel.InterventionRecommended,
                ResourceHealthLevel.InterventionRecommended, TimeSpan.FromDays(8), heavy));
        Assert.Equal([ScanAdvice.UptimeFewDays],
            service.BuildRecommendations(ResourceHealthLevel.Stable, ResourceHealthLevel.Stable, TimeSpan.FromDays(4), []));
        Assert.Empty(service.BuildRecommendations(ResourceHealthLevel.Stable, ResourceHealthLevel.Stable, TimeSpan.FromDays(1), []));
    }

    [Fact]
    public async Task T4_Driver_inventory_returns_advice_in_order()
    {
        var report = await new DriverInformationService(new InventoryRunner()).InspectAsync(CancellationToken.None);

        Assert.Equal([ScanAdvice.Drivers, ScanAdvice.GraphicsDriver], report.Recommendations);
        Assert.All(report.Recommendations, AssertActionable);
    }

    [Fact]
    public void T5_Replaced_advice_is_absent_from_source()
    {
        var source = Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), "src");
        foreach (var path in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(source, path);
            if (relativePath.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
                continue;

            var text = File.ReadAllText(path);
            Assert.All(RemovedAdvice, old =>
                Assert.False(text.Contains(old, StringComparison.Ordinal), $"{relativePath} contient encore « {old} »."));
        }

        Assert.DoesNotContain("À surveiller", File.ReadAllText(Path.Combine(source, "Virgil.Contracts", "ScanRules.cs")), StringComparison.Ordinal);
        Assert.DoesNotContain("À surveiller", File.ReadAllText(Path.Combine(source, "Virgil.Core", "Reports", "ReportMapper.cs")), StringComparison.Ordinal);
    }

    private static void AssertActionable(string advice)
    {
        Assert.DoesNotContain("surveill", advice, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(@"^(Vérifier|Examiner|Consulter|Valider|Comparer|Surveiller)\b", advice);
        Assert.DoesNotMatch(@"\b[Vv]érifier\b", advice);
        if (!advice.StartsWith("Rien à faire pour l'instant", StringComparison.Ordinal))
            Assert.Matches(@"(?i)\b(ouvrez|redémarrez|relancez|fermez|regardez|déplacez|supprimez|lancez|cochez|lisez|vérifiez|utilisez|installez|désinstallez|libérez)\b", advice);
    }

    private sealed class InventoryRunner : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken token) =>
            Task.FromResult(new ProcessRunResult(0, "", ""));

        public Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken token) =>
            throw new InvalidOperationException("Aucun lancement réel.");
    }
}
