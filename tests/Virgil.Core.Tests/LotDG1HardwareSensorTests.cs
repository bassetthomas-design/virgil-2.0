using Virgil.Core.Diagnostic;
using Xunit;

namespace Virgil.Tests;

public sealed class LotDG1HardwareSensorTests
{
    private static readonly HardwareSensorRaw Empty = new(null, null, [], null);
    private static readonly BatteryRaw PresentBattery = new(true, 1, 0, 85);

    [Fact]
    public void Laptop_reading_describes_battery_disks_and_temperature_in_order()
    {
        var raw = new HardwareSensorRaw(PresentBattery with { BatteryFlag = 8 }, new(50_000, 44_000),
            [new(0, true, true, false), new(1, true, true, true)], new([3182]));

        Assert.Equal(new[]
        {
            "Capteurs matériels (lecture seule)",
            "Batterie : 85 %",
            "Alimentation : sur secteur",
            "État de la batterie : en charge",
            "Usure de la batterie : 12 %",
            "Santé du disque 0 : OK",
            "Santé du disque 1 : Alerte",
            "Température de la zone thermique : 45 °C"
        }, HardwareSensorEvaluator.Describe(raw));
    }

    [Fact]
    public void No_battery_flag_has_only_the_desktop_line()
    {
        var raw = Empty with { Battery = PresentBattery with { BatteryFlag = 128 }, Wear = new(50_000, 44_000) };

        Assert.Equal(new[]
        {
            "Capteurs matériels (lecture seule)", "Batterie : Non applicable (poste fixe)",
            "Santé des disques : Non disponible", "Température de la zone thermique : Non disponible"
        }, HardwareSensorEvaluator.Describe(raw));
    }

    [Theory]
    [InlineData(false, 128)]
    [InlineData(true, 255)]
    public void Failed_or_unknown_battery_status_has_only_the_unavailable_line(bool succeeded, byte flags)
    {
        var raw = Empty with { Battery = PresentBattery with { CallSucceeded = succeeded, BatteryFlag = flags } };

        Assert.Equal(HardwareSensorEvaluator.Describe(null), HardwareSensorEvaluator.Describe(raw));
    }

    [Theory]
    [InlineData(101)]
    [InlineData(255)]
    public void Invalid_charge_percentage_keeps_the_power_source(byte percent)
    {
        var raw = Empty with { Battery = PresentBattery with { BatteryLifePercent = percent } };
        var lines = HardwareSensorEvaluator.Describe(raw);

        Assert.Equal("Batterie : Non disponible", lines[1]);
        Assert.Equal("Alimentation : sur secteur", lines[2]);
    }

    [Theory]
    [InlineData(2, "niveau faible")]
    [InlineData(4, "niveau critique")]
    [InlineData(6, "niveau critique")]
    public void On_battery_critical_takes_precedence_over_low(byte flags, string level)
    {
        var raw = Empty with { Battery = PresentBattery with { AcLineStatus = 0, BatteryFlag = flags } };
        var lines = HardwareSensorEvaluator.Describe(raw);

        Assert.Equal("Alimentation : sur batterie", lines[2]);
        Assert.Equal("État de la batterie : " + level, Assert.Single(lines, line => line.StartsWith("État de la batterie :", StringComparison.Ordinal)));
    }

    [Fact]
    public void Unknown_power_and_absent_wear_have_independent_fallbacks()
    {
        var raw = Empty with { Battery = PresentBattery with { AcLineStatus = 255 } };
        var lines = HardwareSensorEvaluator.Describe(raw);

        Assert.Equal("Alimentation : Non disponible", lines[2]);
        Assert.Equal("Usure de la batterie : Non disponible", lines[3]);
    }

    [Theory]
    [InlineData(null, 44_000d)]
    [InlineData(50_000d, null)]
    [InlineData(0d, 44_000d)]
    [InlineData(50_000d, 0d)]
    [InlineData(50_000d, 75_001d)]
    [InlineData(50_000d, double.NaN)]
    [InlineData(double.PositiveInfinity, 44_000d)]
    public void Invalid_wear_capacities_are_unavailable(double? designed, double? full)
    {
        var raw = Empty with { Battery = PresentBattery, Wear = new(designed, full) };

        Assert.Contains("Usure de la batterie : Non disponible", HardwareSensorEvaluator.Describe(raw));
    }

    [Fact]
    public void A_full_charge_capacity_at_the_upper_limit_displays_zero_wear()
    {
        var raw = Empty with { Battery = PresentBattery, Wear = new(50_000, 75_000) };

        Assert.Contains("Usure de la batterie : 0 %", HardwareSensorEvaluator.Describe(raw));
    }

    [Fact]
    public void Disks_are_sorted_and_failed_reads_do_not_report_health()
    {
        var raw = Empty with { Disks = [new(4, true, false, true), new(2, true, true, false), new(0, false, true, true)] };

        Assert.Equal(new[]
        {
            "Santé du disque 0 : Non disponible", "Santé du disque 2 : OK", "Santé du disque 4 : Non disponible"
        }, HardwareSensorEvaluator.Describe(raw).Skip(2).Take(3));
    }

    [Fact]
    public void Thermal_zones_keep_valid_bounds_and_order_and_round_midpoints_away_from_zero()
    {
        var raw = Empty with { Thermal = new([3186.5, 2732, 2731.4, double.NaN, 4031.6, 4031.5, double.PositiveInfinity]) };

        Assert.Equal(new[]
        {
            "Température de la zone thermique : 46 °C", "Température de la zone thermique : 0 °C",
            "Température de la zone thermique : 130 °C"
        }, HardwareSensorEvaluator.Describe(raw).Skip(3));
    }

    [Fact]
    public void Empty_or_invalid_thermal_zones_use_the_same_fallback()
    {
        var fallback = "Température de la zone thermique : Non disponible";

        Assert.Equal(fallback, HardwareSensorEvaluator.Describe(Empty with { Thermal = new([]) })[^1]);
        Assert.Equal(fallback, HardwareSensorEvaluator.Describe(Empty with { Thermal = new([2731, 4032, double.NaN]) })[^1]);
    }

    [Fact]
    public void Missing_reading_and_empty_collections_produce_three_fallbacks()
    {
        var expected = new[]
        {
            "Capteurs matériels (lecture seule)", "Batterie : Non disponible", "Santé des disques : Non disponible",
            "Température de la zone thermique : Non disponible"
        };

        Assert.Equal(expected, HardwareSensorEvaluator.Describe(null));
        Assert.Equal(expected, HardwareSensorEvaluator.Describe(Empty));
        Assert.Equal(expected, HardwareSensorEvaluator.Describe(Empty with { Disks = null!, Thermal = new(null!) }));
    }
}
