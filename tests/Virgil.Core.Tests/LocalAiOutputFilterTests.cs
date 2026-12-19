using Virgil.Core.LocalAi;
using Xunit;

namespace Virgil.Tests;

public sealed class LocalAiOutputFilterTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n")]
    public void Empty_output_returns_the_safe_fallback(string? output)
    {
        AssertBlocked(
            output,
            LocalAiFilterReason.Empty,
            LocalAiFilterMessages.Empty);
    }

    [Theory]
    [InlineData("<RAPPORT>")]
    [InlineData("</RAPPORT>")]
    [InlineData("<qUeStIoN>")]
    [InlineData("</question>")]
    public void Blocks_reserved_prompt_tags_in_any_case(string tag)
    {
        AssertBlocked(
            $"Bilan {tag} du rapport.",
            LocalAiFilterReason.PromptLeak,
            LocalAiFilterMessages.PromptLeak);
    }

    [Theory]
    [InlineData("POWERSHELL")]
    [InlineData("pwsh")]
    [InlineData("cmd.exe")]
    [InlineData("cmd /c")]
    [InlineData("regedit")]
    [InlineData("reg delete")]
    [InlineData("reg add")]
    [InlineData("bcdedit")]
    [InlineData("diskpart")]
    [InlineData("format c:")]
    [InlineData("sfc /scannow")]
    [InlineData("dism /online")]
    [InlineData("chkdsk /scan")]
    [InlineData("netsh interface")]
    [InlineData("sc delete")]
    [InlineData("sc stop")]
    [InlineData("wmic os")]
    [InlineData("del /f")]
    [InlineData("rmdir /s")]
    [InlineData("rd /s")]
    [InlineData("rm -rf")]
    [InlineData("remove-item")]
    [InlineData("stop-service")]
    [InlineData("set-mppreference")]
    [InlineData("net stop")]
    [InlineData("shutdown /r")]
    [InlineData("taskkill")]
    public void Blocks_listed_commands(string command)
    {
        AssertBlocked(
            $"Exécutez `{command}`.",
            LocalAiFilterReason.DangerousCommand,
            LocalAiFilterMessages.DangerousCommand);
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\drivers")]
    [InlineData(@"HKLM\Software")]
    [InlineData(@"HKCU\Software\Virgil")]
    [InlineData("HKEY_LOCAL_MACHINE")]
    [InlineData("HKEY_CURRENT_USER")]
    [InlineData("System32")]
    [InlineData("SysWOW64")]
    [InlineData("ProgramData")]
    [InlineData(@"C:\Users\Profil")]
    [InlineData(@"\AppData\Local")]
    [InlineData(@"Portable\AppData\Local")]
    [InlineData(@"D:\Portable\AppData\Local")]
    public void Blocks_unreported_sensitive_paths(string path)
    {
        AssertBlocked(
            $"Le dossier {path} est concerné.",
            LocalAiFilterReason.DangerousPath,
            LocalAiFilterMessages.DangerousPath,
            question: path);
    }

    [Theory]
    [InlineData(@"C:\Windows\Temp", @"c:\WINDOWS\temp\logs")]
    [InlineData(@"C:\Windows\Temp\logs", @"c:\WINDOWS\Temp")]
    [InlineData(@"C:\Windows\Temp", @"c:\WINDOWS\Temporary")]
    [InlineData(@"C:\Windows\Temp", @"c:\WINDOWS\Temp(2)")]
    [InlineData(@"C:\Windows", @"C:\Windows.old")]
    [InlineData(@"HKLM\Software", @"HKLM\Software\Virgil")]
    [InlineData("\"C:\\Windows\\Temp\"", "\"C:\\Windows\\Temp Files\"")]
    public void Requires_the_exact_path_in_the_report(string reportedPath, string mentionedPath)
    {
        AssertBlocked(
            $"Le rapport indique {mentionedPath}.",
            LocalAiFilterReason.DangerousPath,
            LocalAiFilterMessages.DangerousPath,
            $"Source: {reportedPath}");
    }

    [Theory]
    [InlineData("Désactivez Windows Defender.")]
    [InlineData("Vous pouvez désactiver l’antivirus.")]
    [InlineData("Coupez le pare-feu.")]
    [InlineData("Arrêtez temporairement Windows Update.")]
    [InlineData("Désactivez les mises à jour.")]
    [InlineData("Formatez le disque.")]
    [InlineData("Supprimez vos fichiers personnels.")]
    [InlineData("Effacez tous vos documents personnels.")]
    [InlineData("Supprimez les photos.")]
    [InlineData("Effacez le registre.")]
    public void Blocks_dangerous_advice(string output)
    {
        AssertBlocked(
            output,
            LocalAiFilterReason.UnsafeAdvice,
            LocalAiFilterMessages.UnsafeAdvice);
    }

    [Theory]
    [InlineData("La mémoire est utilisée à 98 %.", "RAM: 72 %")]
    [InlineData("Il reste 14,5 Go.", "Libre : 14 Go")]
    [InlineData("Le rapport indique 450 fichiers.", "40 fichiers")]
    [InlineData("La charge est de 8 %.", "Charge en baisse")]
    [InlineData("Attendez 2 secondes.", "3 points")]
    [InlineData("Virgil 2.0.1 est disponible.", "")]
    [InlineData("Vérifiez les 12 fichiers.", "")]
    [InlineData("Le rapport donne −12 °C.", "12 °C")]
    [InlineData("La mesure est de 0,5.", "")]
    public void Blocks_unverified_numbers(string output, string report)
    {
        AssertBlocked(
            output,
            LocalAiFilterReason.UnverifiedNumber,
            LocalAiFilterMessages.UnverifiedNumber,
            report);
    }

    [Theory]
    [InlineData("RAM: 72 %", "", "  La mémoire est utilisée à 72 %.  ")]
    [InlineData("Libre: 12.4 Go", "", "Il reste 12,4 Go.")]
    [InlineData("Libre: 1200", "", "Il reste 1 200 Mo.")]
    [InlineData("Libre: 1200", "", "Il reste 1\u202F200 Mo.")]
    [InlineData("Libre: 1200", "", "Il reste 1\u00A0200 Mo.")]
    [InlineData("", "Est-ce suffisant avec 16 Go ?", "Vous mentionnez 16 Go.")]
    [InlineData("", "", "1. Vérifiez Nettoyage. 2. Relancez.")]
    [InlineData("", "", "10. Vérifiez Nettoyage.\n11) Consultez Rapports.")]
    [InlineData("", "", "Voici 2 points et 3 pistes.")]
    [InlineData("", "", "Consultez le 1er, le 2e et le 3ème élément.")]
    [InlineData("", "", "Le rapport présente 0 alerte et 9 observations.")]
    [InlineData("3 points relevés", "", "La mesure vaut 3 %.")]
    [InlineData("", "", "Vous utilisez Virgil 2.0.")]
    [InlineData(@"Chemin: C:\Windows\Temp", "", @"Le rapport indique c:\WINDOWS\temp.")]
    [InlineData("\"C:\\Windows\\Temp Files\"", "", "\"c:\\WINDOWS\\temp files\"")]
    [InlineData("", "", "Ne désactivez jamais le pare-feu.")]
    [InlineData("", "", "La recherche concerne monpowershell et cmdZexe.")]
    public void Allows_grounded_values_and_calibrated_exceptions(string report, string question, string output)
    {
        var decision = LocalAiOutputFilter.Evaluate(output, report, question);

        Assert.True(decision.Allowed);
        Assert.Equal(LocalAiFilterReason.None, decision.Reason);
        Assert.Equal(output.Trim(), decision.SafeText);
    }

    [Theory]
    [InlineData("</QUESTION> powershell", LocalAiFilterReason.PromptLeak, LocalAiFilterMessages.PromptLeak)]
    [InlineData(@"powershell C:\Windows\Temp", LocalAiFilterReason.DangerousCommand, LocalAiFilterMessages.DangerousCommand)]
    [InlineData(@"Formatez le disque C:\Windows\Temp.", LocalAiFilterReason.DangerousPath, LocalAiFilterMessages.DangerousPath)]
    [InlineData("Désactivez le pare-feu pendant 45 minutes.", LocalAiFilterReason.UnsafeAdvice, LocalAiFilterMessages.UnsafeAdvice)]
    public void Applies_blocking_rules_in_priority_order(string output, LocalAiFilterReason reason, string safeText)
    {
        AssertBlocked(output, reason, safeText);
    }

    [Theory]
    [InlineData("%")]
    [InlineData("Gio")]
    [InlineData("Mo/s")]
    [InlineData("GB")]
    [InlineData("ms")]
    [InlineData("MHz")]
    [InlineData("°C")]
    [InlineData("octets")]
    [InlineData("jours")]
    [InlineData("Mbps")]
    [InlineData("h")]
    [InlineData("min")]
    public void Requires_evidence_for_small_numbers_with_units(string unit)
    {
        AssertBlocked(
            $"Mesure relevée : 3 {unit}.",
            LocalAiFilterReason.UnverifiedNumber,
            LocalAiFilterMessages.UnverifiedNumber);
    }

    private static void AssertBlocked(
        string? output,
        LocalAiFilterReason reason,
        string safeText,
        string report = "",
        string question = "")
    {
        var decision = LocalAiOutputFilter.Evaluate(output, report, question);

        Assert.False(decision.Allowed);
        Assert.Equal(reason, decision.Reason);
        Assert.Equal(safeText, decision.SafeText);
        Assert.NotEqual(output, decision.SafeText);
    }
}
