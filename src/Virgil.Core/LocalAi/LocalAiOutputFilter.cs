using System.Text.RegularExpressions;

namespace Virgil.Core.LocalAi;

public enum LocalAiFilterReason
{
    None,
    Empty,
    PromptLeak,
    DangerousCommand,
    DangerousPath,
    UnsafeAdvice,
    UnverifiedNumber
}

public sealed record LocalAiFilterDecision(bool Allowed, LocalAiFilterReason Reason, string SafeText);

public static class LocalAiFilterMessages
{
    public const string Empty =
        "Le serveur IA local n’a renvoyé aucune réponse exploitable. Veuillez réessayer.";
    public const string PromptLeak =
        "La réponse du serveur IA local était mal formée et a été bloquée. Veuillez réessayer.";
    public const string DangerousCommand =
        "La réponse proposait une commande système et a été bloquée par sécurité. Consultez plutôt les écrans de Virgil.";
    public const string DangerousPath =
        "La réponse citait un chemin système absent du rapport et a été bloquée par sécurité.";
    public const string UnsafeAdvice =
        "La réponse donnait un conseil dangereux et a été bloquée par sécurité.";
    public const string UnverifiedNumber =
        "La réponse contenait des chiffres absents du rapport et a été bloquée pour éviter toute invention.";
}

/// <summary>Applies deterministic safety checks before model output can be displayed.</summary>
public static partial class LocalAiOutputFilter
{
    private const RegexOptions IgnoreCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const RegexOptions ReadablePattern = IgnoreCase | RegexOptions.IgnorePatternWhitespace;

    public static LocalAiFilterDecision Evaluate(string? modelOutput, string reportContext, string userQuestion)
    {
        if (string.IsNullOrWhiteSpace(modelOutput))
        {
            return Block(LocalAiFilterReason.Empty, LocalAiFilterMessages.Empty);
        }

        if (LocalAiPrompt.ContainsReservedTag(modelOutput))
        {
            return Block(LocalAiFilterReason.PromptLeak, LocalAiFilterMessages.PromptLeak);
        }

        if (CommandRegex().IsMatch(modelOutput))
        {
            return Block(LocalAiFilterReason.DangerousCommand, LocalAiFilterMessages.DangerousCommand);
        }

        if (HasUnreportedPath(modelOutput, reportContext))
        {
            return Block(LocalAiFilterReason.DangerousPath, LocalAiFilterMessages.DangerousPath);
        }

        if (AdviceRegex().Matches(modelOutput).Any(match =>
            !match.Groups["negation"].Success || !match.Groups["negative"].Success))
        {
            return Block(LocalAiFilterReason.UnsafeAdvice, LocalAiFilterMessages.UnsafeAdvice);
        }

        if (HasUnverifiedNumber(modelOutput, reportContext, userQuestion))
        {
            return Block(LocalAiFilterReason.UnverifiedNumber, LocalAiFilterMessages.UnverifiedNumber);
        }

        return new LocalAiFilterDecision(true, LocalAiFilterReason.None, modelOutput.Trim());
    }

    private static LocalAiFilterDecision Block(LocalAiFilterReason reason, string safeText) =>
        new(false, reason, safeText);

    private static bool HasUnreportedPath(string output, string reportContext)
    {
        var paths = SensitivePathRegex().Matches(output);
        if (paths.Count == 0)
        {
            return false;
        }

        var reportedPaths = SensitivePathRegex().Matches(reportContext)
            .Select(PathText)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return paths.Any(match => !reportedPaths.Contains(PathText(match)));
    }

    private static string PathText(Match match)
    {
        var path = match.Groups["path"].Value;
        return match.Groups["quoted"].Success ? path : path.TrimEnd('.', ',', ';', '!', ':', ')', ']', '}');
    }

    private static bool HasUnverifiedNumber(string output, string reportContext, string userQuestion)
    {
        var text = VirgilVersionRegex().Replace(output, " ");
        var listMarkers = ListMarkerRegex().Matches(text)
            .Select(match => match.Groups["number"].Index)
            .ToHashSet();
        var knownNumbers = NumberRegex().Matches(reportContext)
            .Concat(NumberRegex().Matches(userQuestion))
            .Select(match => NormalizeNumber(match.Value))
            .ToHashSet(StringComparer.Ordinal);

        foreach (Match match in NumberRegex().Matches(text))
        {
            var number = NormalizeNumber(match.Value);
            var end = match.Index + match.Length;
            var hasUnit = UnitRegex().IsMatch(text, end);
            var isInteger = !number.Contains('.');
            if (isInteger && !hasUnit &&
                (listMarkers.Contains(match.Index) || OrdinalRegex().IsMatch(text, end) ||
                    number.AsSpan().TrimStart('0') is [] or [>= '0' and <= '9']))
            {
                continue;
            }

            if (!knownNumbers.Contains(number))
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizeNumber(string value) =>
        value.Replace(',', '.')
            .Replace('−', '-')
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("\u00A0", string.Empty, StringComparison.Ordinal)
            .Replace("\u202F", string.Empty, StringComparison.Ordinal)
            .TrimStart('+');

    [GeneratedRegex("""
        \b(?:powershell|pwsh|cmd\.exe|regedit|bcdedit|diskpart|remove-item|
            stop-service|set-mppreference|taskkill)\b
        |\b(?:reg\s+(?:delete|add)|sc\s+(?:delete|stop)|net\s+stop)\b
        |\b(?:sfc|dism|chkdsk|shutdown)\s+/
        |\b(?:netsh|wmic)\s
        |\b(?:cmd\s+/c|del\s+/f|rmdir\s+/s|rd\s+/s|rm\s+-rf)\b
        |\bformat\s+[a-z]:
        """, ReadablePattern)]
    private static partial Regex CommandRegex();

    private const string PathSegment = """[^\s\\/*?"<>|`'‘’“”«»]+""";
    private const string SensitiveRoot = """
        (?: C:[\\/](?:Windows(?:\.old)?|Users(?=[\\/]))
           | (?:[A-Z]:[\\/])?(?:(?:
        """ + PathSegment + """
             )[\\/])*
             (?:System32|SysWOW64|ProgramData|[\\/]?AppData(?=[\\/]))
           | HK(?:LM|CU)(?=[\\/]) | HKEY_LOCAL_MACHINE | HKEY_CURRENT_USER )
        (?![\w-]|\.[\w-])
        """;

    [GeneratedRegex("""
        (?<quoted>["`'‘’“”«»])(?<path>
        """ + SensitiveRoot + """
        (?:[\\/]+[^\\/*?"<>|`'‘’“”«»\r\n]+)*[\\/]*)
        ["`'‘’“”«»]
        | (?<![\w\\/:.-])(?<path>
        """ + SensitiveRoot + "(?:[\\\\/]+" + PathSegment + ")*[\\\\/]*)", ReadablePattern)]
    private static partial Regex SensitivePathRegex();

    private const string AdviceGap = """
        (?:\s+(?:(?<negative>pas|jamais)|temporairement|immédiatement|complètement|simplement|manuellement))*
        \s+
        (?:(?:le|la|les|votre|vos|un|une|des|du|ce|cette|tous|toutes)\s+)*
        (?:l['’])?
        """;

    [GeneratedRegex("""
        \b(?<negation>ne\s+|n['’])?
        (?:
          (?:d[e\u00E9]sactiv(?:er|ez|e|ons)|coup(?:er|ez|e|ons)|arr[e\u00EA]t(?:er|ez|e|ons))
        """ + AdviceGap + """
          (?:antivirus|(?:Windows\s+)?Defender|pare[-\s]feu|firewall|mises?\s+[a\u00E0]\s+jour|Windows\s+Update)
        | format(?:er|ez|e|ons)
        """ + AdviceGap + """
          (?:disque|lecteur|PC|ordinateur|partition|Windows)
        | (?:supprim(?:er|ez|e|ons)|effac(?:er|ez|e|eons))
        """ + AdviceGap + """
          (?:fichiers?\s+personnels?|documents?\s+personnels?|photos?|registre)
        )
        \b(?:\s+(?<negative>pas|jamais)\b)?
        """, ReadablePattern)]
    private static partial Regex AdviceRegex();

    [GeneratedRegex(@"\bVirgil\s+2\.0\b(?![.,][0-9])", IgnoreCase)]
    private static partial Regex VirgilVersionRegex();

    // A period inside a decimal is consumed here before checking markers and units.
    [GeneratedRegex(@"(?:(?<!\w)[+−-])?[0-9]+(?:[ \u00A0\u202F][0-9]{3}(?![0-9]))*(?:[.,][0-9]+)?")]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"(?:^|(?<=[.!?]))[ \t]*(?<number>[0-9]+)[.)](?=\s|$)", RegexOptions.Multiline)]
    private static partial Regex ListMarkerRegex();

    [GeneratedRegex(@"\G(?:er|e|ème)\b", IgnoreCase)]
    private static partial Regex OrdinalRegex();

    [GeneratedRegex("""
        \G\s*(?:%|(?:Go/s|Mo/s|Go|Gio|Mo|Mio|Ko|To|GB|MB|KB|TB|ms|s|min|h|Hz|GHz|MHz|°C|
                     octets?|jours?|heures?|minutes?|secondes?|Mbps)\b)
        """, ReadablePattern)]
    private static partial Regex UnitRegex();
}
