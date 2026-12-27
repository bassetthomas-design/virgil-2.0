using Virgil.Core.Diagnostic;
using Virgil.Infrastructure.Windows.Diagnostic;
using Xunit;

namespace Virgil.Tests;

public sealed class LotDG2DiagnosticMeasureTests
{
    [Theory]
    [InlineData(273.15, 2731.5)]
    [InlineData(318.2, 3182)]
    [InlineData(403.15, 4031.5)]
    public void Thermal_fallback_converts_kelvin_to_tenths(double kelvin, double expected)
    {
        var tenths = HardwareSensorMeasurements.ToTenthsKelvin(kelvin);
        Assert.NotNull(tenths);
        Assert.Equal(expected, tenths.Value, precision: 6);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(273.14)]
    [InlineData(403.16)]
    [InlineData(3182)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Thermal_fallback_rejects_invalid_values(double kelvin) =>
        Assert.Null(HardwareSensorMeasurements.ToTenthsKelvin(kelvin));

    [Theory]
    [InlineData(0, "Error", "OK")]
    [InlineData(1, "OK", "Alerte")]
    [InlineData(2, null, "Alerte")]
    [InlineData(5, null, "Non disponible")]
    [InlineData(5, "OK", "OK")]
    [InlineData(3, "Degraded", "Alerte")]
    [InlineData(null, "Pred Fail", "Alerte")]
    [InlineData(null, "Error", "Alerte")]
    [InlineData(null, "Unknown", "Non disponible")]
    public void Disk_health_uses_real_storage_status_then_the_same_drives_cim_status(int? healthStatus, string? status, string label)
    {
        var disk = new DiskHealthRaw(2, false, false, false)
        {
            WmiPredictFailure = HardwareSensorMeasurements.WmiPredictFailure(healthStatus, status)
        };
        var lines = HardwareSensorEvaluator.Describe(new(null, null, [disk], null));
        Assert.Contains("Santé du disque 2 : " + label, lines);
    }

    [Fact]
    public void Successful_ioctl_takes_precedence_over_wmi()
    {
        var disk = new DiskHealthRaw(2, true, true, true) { WmiPredictFailure = false };
        var lines = HardwareSensorEvaluator.Describe(new(null, null, [disk], null));
        Assert.Contains("Santé du disque 2 : Alerte", lines);
    }

    [Fact]
    public void Enumerated_disk_numbers_are_exact_even_above_the_probe_range()
    {
        Assert.Equal(new[] { 1, 4, 20 }, WindowsHardwareSensorProbe.DiskCandidates([4, -1, 20, 1, 4]));
        Assert.Empty(WindowsHardwareSensorProbe.DiskCandidates([]));
        Assert.Equal(Enumerable.Range(0, 16), WindowsHardwareSensorProbe.DiskCandidates(null));
    }

    [Theory]
    [InlineData(false, null, true)]
    [InlineData(false, 2, false)]
    [InlineData(false, 3, false)]
    [InlineData(false, 5, true)]
    [InlineData(false, 32, true)]
    [InlineData(false, 123, false)]
    [InlineData(true, 5, true)]
    public void Without_inventory_only_evidence_of_presence_keeps_the_disk(bool enumerated, int? openError, bool expected) =>
        Assert.Equal(expected, WindowsHardwareSensorProbe.IsPresentDisk(enumerated, openError));

    [Fact]
    public void Battery_capacity_pairs_by_name_across_different_row_orders()
    {
        var wear = HardwareSensorMeasurements.MatchBatteryCapacities(
            [("BAT0", 40_000), ("BAT1", 50_000)], [("BAT1", 20_000), ("BAT0", 32_000)]);
        Assert.Equal(new WearRaw(40_000, 32_000), wear);
    }

    [Fact]
    public void Battery_capacity_only_falls_back_to_anonymous_rows_when_each_side_has_one()
    {
        var wear = HardwareSensorMeasurements.MatchBatteryCapacities([(null, 50_000)], [("BAT0", 44_000)]);
        Assert.Equal(new WearRaw(50_000, 44_000), wear);

        var unmatched = HardwareSensorMeasurements.MatchBatteryCapacities(
            [("BAT0", 50_000), (null, 40_000)], [("BAT1", 44_000), (null, 35_000)]);
        Assert.Equal(new WearRaw(null, null), unmatched);
        Assert.Equal(new WearRaw(null, null),
            HardwareSensorMeasurements.MatchBatteryCapacities([("BAT0", 50_000)], [("BAT1", 44_000)]));
    }
}
