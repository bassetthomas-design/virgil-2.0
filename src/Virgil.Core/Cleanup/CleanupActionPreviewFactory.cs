using System.Globalization;
using Virgil.Contracts;
using Virgil.Contracts.Actions;
using Virgil.Core.Actions;

namespace Virgil.Core.Cleanup;

public static class CleanupActionPreviewFactory
{
    public static ActionPreview Create(CleanupZonePreview preview)
    {
        var definition = preview.Definition;
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ZoneId"] = definition.Id.ToString(),
            ["Root"] = definition.RootPath,
            ["Group"] = definition.Group.ToString(),
            ["Personal"] = definition.IsPersonalFolder.ToString(),
            ["NeedsReview"] = definition.NeedsReview.ToString(),
            ["SoftwareName"] = definition.SoftwareName ?? "",
            ["RemnantRoot"] = definition.ValidatedRemnantRoot ?? "",
            ["AllowedRoot"] = definition.RemnantAllowedRoot ?? "",
            ["RemnantZones"] = System.Text.Json.JsonSerializer.Serialize(definition.RemnantZones),
            ["RegistryReadOnly"] = string.Join("\n", definition.RegistryKeys),
            ["GeneratedAt"] = preview.GeneratedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
        };
        var eligible = preview.Candidates.Where(candidate => candidate.IsEligible).ToList();
        if (definition.Id == CleanupZoneId.RecycleBin)
        {
            parameters["ItemCount"] = preview.EligibleFileCount.ToString(CultureInfo.InvariantCulture);
            parameters["EligibleBytes"] = preview.EligibleBytes.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            parameters["QuarantineRetentionDays"] = preview.QuarantineRetentionDays.ToString(CultureInfo.InvariantCulture);
            parameters["EligibleFileCount"] = preview.EligibleFileCount.ToString(CultureInfo.InvariantCulture);
            parameters["EligibleBytes"] = preview.EligibleBytes.ToString(CultureInfo.InvariantCulture);
            for (var i = 0; i < eligible.Count; i++)
            {
                var index = i.ToString(CultureInfo.InvariantCulture);
                parameters["Size:" + index] = eligible[i].SizeBytes.ToString(CultureInfo.InvariantCulture);
                parameters["LastWriteUtc:" + index] = eligible[i].LastWriteTimeUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
            }
        }
        var risk = Risk(preview);
        var id = "cleanup.zone." + definition.Id.ToString().ToLowerInvariant();
        if (definition.Id is CleanupZoneId.OldDownloads or CleanupZoneId.SoftwareLeftovers)
            id += "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
                definition.RootPath + "\n" + string.Join("\n", eligible.Select(c => c.FullPath)))));
        return new ActionPreview(id,
            (definition.IsPersonalFolder ? "Dossier personnel — " : "") + definition.DisplayName, risk,
            SystemCleanupZones.Handles(definition.Id) ? [definition.RootPath] : eligible.Select(candidate => candidate.FullPath).ToArray(),
            parameters, [definition.Effect],
            definition.RequiresElevation, false, Reversibility.None, []);
    }

    public static RiskLevel Risk(CleanupZonePreview preview)
    {
        var definition = preview.Definition;
        var files = definition.Id != CleanupZoneId.RecycleBin;
        var eligible = preview.Candidates.Where(candidate => candidate.IsEligible);
        // Advanced Medium zones and the recycle bin retain their independent reinforced requirement (0e-2).
        var risk = definition.RiskLevel.ToRiskLevel();
        if (definition.RequiresReinforcedConfirmation && risk < RiskLevel.Sensitive)
            risk = RiskLevel.Sensitive;
        if (files && (definition.IsPersonalFolder || eligible.Any(c => c.IsPersonalFolder))) risk = RiskLevel.Critical;
        if (definition.Id == CleanupZoneId.WindowsOld) risk = RiskLevel.Critical;
        return risk;
    }
}
