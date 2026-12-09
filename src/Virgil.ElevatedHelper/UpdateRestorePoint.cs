using System.Globalization;
using System.Text.Json;
using Virgil.Contracts;

namespace Virgil.ElevatedHelper;

internal static class UpdateRestorePoint
{
    private sealed record Point(int SequenceNumber, string? Description, DateTimeOffset CreationTime);
    internal const string ReadScript = """
        $ErrorActionPreference='Stop'
        $points=@(Get-ComputerRestorePoint | ForEach-Object {
          [pscustomobject]@{SequenceNumber=[int]$_.SequenceNumber;Description=$_.Description;CreationTime=([Management.ManagementDateTimeConverter]::ToDateTime($_.CreationTime).ToUniversalTime().ToString('o'))}
        })
        ConvertTo-Json -InputObject $points -Compress
        """;

    internal static ElevatedCommandSpec PowerShell(string script) => new("WindowsPowerShell\\v1.0\\powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", script]) { NonInterruptible = true };

    internal static async Task<(bool Success, string Output, string Detail)> EnsureAsync(ElevatedInterventionRequest request,
        IElevatedCommandRunner commands, CancellationToken token, IProgress<InterventionProgress>? progress, TimeProvider timeProvider,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        if (!Guid.TryParseExact(request.RestoreSessionId, "D", out _)) return (false, "Session de restauration invalide.", "");
        if (request.ActionId == InterventionId.InstallMicrosoftUpdates && request.RestorePointSequenceNumber is not > 0)
            return (false, "Numéro de séquence du point de restauration invalide. Installation bloquée.", "");
        progress?.Report(new() { Step = "Vérification du point de restauration" });
        token.ThrowIfCancellationRequested();
        var initial = await ReadAsync(commands).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (initial.Points is not { } points) return ReadFailure(initial.Command, null);

        var now = timeProvider.GetUtcNow();
        if (request.ActionId == InterventionId.InstallMicrosoftUpdates)
        {
            var exact = points.FirstOrDefault(p => p.SequenceNumber == request.RestorePointSequenceNumber && Recent(p, now, 24));
            return exact is null ? (false, Failure, "") : (true, Selected(exact), "");
        }
        var description = "Virgil mises à jour " + request.RestoreSessionId;
        var session = points.Where(p => p.Description == description && Recent(p, now, 2)).MaxBy(p => p.SequenceNumber);
        if (session is not null) return (true, Selected(session), "");

        var previousNumbers = points.Select(p => p.SequenceNumber).ToHashSet();
        progress?.Report(new() { Step = "Création du point de restauration" });
        token.ThrowIfCancellationRequested();
        var creation = await commands.RunAsync(PowerShell("$ErrorActionPreference='Stop'; Checkpoint-Computer -Description '" + description + "' -RestorePointType MODIFY_SETTINGS")).ConfigureAwait(false);
        delay ??= Task.Delay;
        Point? existing = null;
        ElevatedCommandResult? readError = null;
        var invalidPoint = false;
        for (var attempt = 0; attempt <= (creation.ExitCode == 0 ? 3 : 0); attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (attempt > 0) await delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var read = await ReadAsync(commands).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (read.Points is not { } after)
            {
                readError = read.Command;
                continue;
            }

            readError = null;
            now = timeProvider.GetUtcNow();
            var newlyVisible = after.Where(p => !previousNumbers.Contains(p.SequenceNumber) && Recent(p, now, 2));
            session = newlyVisible.Where(p => p.Description == description).MaxBy(p => p.SequenceNumber);
            if (session is not null) return (true, Selected(session), "");
            existing = after.Where(p => Recent(p, now, 24)).MaxBy(p => p.CreationTime);
            invalidPoint = after.Any(p => !previousNumbers.Contains(p.SequenceNumber) && !Recent(p, now, 2));
        }

        if (readError is { } error) return ReadFailure(error, creation);
        if (existing is not null)
        {
            var date = existing.CreationTime.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.GetCultureInfo("fr-FR"));
            var descriptionAtDate = $"{date} ({Safe(existing.Description)})";
            var note = previousNumbers.Contains(existing.SequenceNumber)
                ? $"point existant du {descriptionAtDate} réutilisé"
                : $"point apparu pendant la création du {descriptionAtDate} retenu : description différente de celle de la session";
            return (true, Selected(existing) + "\nVIRGIL|restore-point|INFO|" + note, "");
        }

        var detail = Detail($"{nameof(creation)}={creation.ExitCode} {creation.StandardError}");
        if (creation.ExitCode != 0)
            return (false, $"Point de restauration non vérifié : création refusée (code {creation.ExitCode}). Activez la protection du système puis réessayez. Installation bloquée.", detail);
        if (invalidPoint) return (false, Failure, detail);
        return (false, "Point de restauration non vérifié : point créé mais introuvable à la relecture. Installation bloquée.", detail);
    }

    private static bool Recent(Point point, DateTimeOffset now, int hours) =>
        point.SequenceNumber > 0 && point.CreationTime <= now && point.CreationTime >= now.AddHours(-hours);

    private static (bool Success, string Output, string Detail) ReadFailure(ElevatedCommandResult read, ElevatedCommandResult? creation) =>
        (false, $"Point de restauration non vérifié : lecture impossible (code {read.ExitCode}). Installation bloquée.",
            Detail($"lecture={read.ExitCode} {read.StandardError}" +
                (creation is null ? "" : $" {nameof(creation)}={creation.ExitCode} {creation.StandardError}")));

    private static string Detail(string value)
    {
        var safe = Safe(value).Trim();
        return safe[..Math.Min(safe.Length, 300)];
    }

    private static string Safe(string? value) => (value ?? "").ReplaceLineEndings(" ").Replace('|', ' ');
    private static string Selected(Point point) => "VIRGIL|restore-point|OK|" + point.SequenceNumber.ToString(CultureInfo.InvariantCulture);
    private const string Failure = "Point de restauration non vérifié. Activez la protection du système puis réessayez. Installation bloquée.";

    private static async Task<(Point[]? Points, ElevatedCommandResult Command)> ReadAsync(IElevatedCommandRunner commands)
    {
        var result = await commands.RunAsync(PowerShell(ReadScript)).ConfigureAwait(false);
        if (result.ExitCode != 0) return (null, result);
        try
        {
            using var json = JsonDocument.Parse(result.StandardOutput);
            var points = json.RootElement.ValueKind == JsonValueKind.Object
                ? [json.RootElement.Deserialize<Point>()!]
                : json.RootElement.Deserialize<Point[]>();
            return (points is not null && points.All(point => point is not null) ? points : null, result);
        }
        catch (JsonException)
        {
            return (null, result);
        }
    }
}
