using System.Globalization;

namespace Virgil.Core.Diagnostic;

public sealed record BatteryRaw(bool CallSucceeded, byte AcLineStatus, byte BatteryFlag, byte BatteryLifePercent);
public sealed record DiskHealthRaw(int Index, bool Opened, bool IoctlSucceeded, bool PredictFailure)
{
    public bool? WmiPredictFailure { get; init; }
}
public sealed record WearRaw(double? DesignedCapacity, double? FullChargedCapacity);
public sealed record ThermalRaw(IReadOnlyList<double> TenthsKelvin);
public sealed record HardwareSensorRaw(BatteryRaw? Battery, WearRaw? Wear, IReadOnlyList<DiskHealthRaw> Disks, ThermalRaw? Thermal);

public interface IHardwareSensorProbe
{
    Task<HardwareSensorRaw> ReadAsync(CancellationToken cancellationToken);
}

public static class HardwareSensorMeasurements
{
    public static double? ToTenthsKelvin(double kelvin)
    {
        var tenths = kelvin * 10;
        return IsValidTenthsKelvin(tenths) ? tenths : null;
    }

    public static bool IsValidTenthsKelvin(double tenths) => tenths / 10 - 273.15 is >= 0 and <= 130;

    public static bool? WmiPredictFailure(int? healthStatus, string? status) => healthStatus switch
    {
        0 => false,
        1 or 2 => true,
        _ => status?.Trim().ToUpperInvariant() switch
        {
            "OK" => false,
            "PRED FAIL" or "ERROR" or "DEGRADED" => true,
            _ => null
        }
    };

    public static WearRaw MatchBatteryCapacities(IReadOnlyList<(string? InstanceName, double? Capacity)> designed,
        IReadOnlyList<(string? InstanceName, double? Capacity)> full)
    {
        if (designed.Count == 1 && full.Count == 1 &&
            (string.IsNullOrWhiteSpace(designed[0].InstanceName) || string.IsNullOrWhiteSpace(full[0].InstanceName)))
            return new(designed[0].Capacity, full[0].Capacity);

        foreach (var group in designed.Where(row => !string.IsNullOrWhiteSpace(row.InstanceName))
                     .GroupBy(row => row.InstanceName, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Count() != 1) continue;
            var matches = full.Where(row => StringComparer.OrdinalIgnoreCase.Equals(group.Key, row.InstanceName)).ToArray();
            if (matches.Length != 1) continue;
            var capacity = group.Single().Capacity;
            if (capacity is > 0 && double.IsFinite(capacity.Value) &&
                matches[0].Capacity is > 0 and var charged && double.IsFinite(charged) && charged / capacity.Value <= 1.5)
                return new(capacity, charged);
        }
        return new(null, null);
    }
}

public static class HardwareSensorEvaluator
{
    private const string Unavailable = "Non disponible";
    private const string ThermalPrefix = "Température de la zone thermique : ";

    public static IReadOnlyList<string> Describe(HardwareSensorRaw? raw)
    {
        var lines = new List<string> { "Capteurs matériels (lecture seule)" };
        DescribeBattery(lines, raw?.Battery, raw?.Wear);
        DescribeDisks(lines, raw?.Disks);
        DescribeThermal(lines, raw?.Thermal?.TenthsKelvin);
        return lines.AsReadOnly();
    }

    private static void DescribeBattery(List<string> lines, BatteryRaw? battery, WearRaw? wear)
    {
        if (battery is not { CallSucceeded: true } || battery.BatteryFlag == 255)
        {
            lines.Add("Batterie : Non disponible");
            return;
        }
        if ((battery.BatteryFlag & 128) != 0)
        {
            lines.Add("Batterie : Non applicable (poste fixe)");
            return;
        }

        lines.Add("Batterie : " + (battery.BatteryLifePercent <= 100 ? Percent(battery.BatteryLifePercent) : Unavailable));
        lines.Add("Alimentation : " + (battery.AcLineStatus switch
        {
            1 => "sur secteur",
            0 => "sur batterie",
            _ => Unavailable
        }));
        if ((battery.BatteryFlag & 8) != 0) lines.Add("État de la batterie : en charge");
        if ((battery.BatteryFlag & 4) != 0) lines.Add("État de la batterie : niveau critique");
        else if ((battery.BatteryFlag & 2) != 0) lines.Add("État de la batterie : niveau faible");
        lines.Add("Usure de la batterie : " + DescribeWear(wear));
    }

    private static string DescribeWear(WearRaw? wear)
    {
        if (wear is not { DesignedCapacity: > 0 and var designed, FullChargedCapacity: > 0 and var full } ||
            !double.IsFinite(designed) || !double.IsFinite(full)) return Unavailable;

        var ratio = full / designed;
        return ratio <= 1.5 ? Percent(Math.Max(0, Math.Round(100 * (1 - ratio)))) : Unavailable;
    }

    private static void DescribeDisks(List<string> lines, IReadOnlyList<DiskHealthRaw>? disks)
    {
        var start = lines.Count;
        try
        {
            if (disks is not null)
                lines.AddRange(disks.Where(disk => disk is not null).OrderBy(disk => disk.Index).Select(disk =>
                {
                    var failure = disk.Opened && disk.IoctlSucceeded ? disk.PredictFailure : disk.WmiPredictFailure;
                    var health = failure is null ? Unavailable : failure.Value ? "Alerte" : "OK";
                    return $"Santé du disque {disk.Index.ToString(CultureInfo.InvariantCulture)} : {health}";
                }).ToArray());
        }
        catch (Exception) { }
        if (lines.Count == start) lines.Add("Santé des disques : Non disponible");
    }

    private static void DescribeThermal(List<string> lines, IReadOnlyList<double>? temperatures)
    {
        var start = lines.Count;
        try
        {
            if (temperatures is not null)
                lines.AddRange(temperatures.Select(value => value / 10 - 273.15)
                    .Where(celsius => celsius is >= 0 and <= 130)
                    .Select(celsius => ThermalPrefix + Math.Round(celsius, MidpointRounding.AwayFromZero)
                        .ToString(CultureInfo.InvariantCulture) + " °C").ToArray());
        }
        catch (Exception) { }
        if (lines.Count == start) lines.Add(ThermalPrefix + Unavailable);
    }

    private static string Percent(double value) => value.ToString(CultureInfo.InvariantCulture) + " %";
}
