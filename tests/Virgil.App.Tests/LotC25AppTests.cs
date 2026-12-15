using System.Text.RegularExpressions;
using Virgil.App.ViewModels;
using Virgil.Core.Status;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC25AppTests
{
    [Theory]
    [InlineData("disk-C:")]
    [InlineData("space.C:")]
    [InlineData("cleanup-potential-warning")]
    [InlineData("cleanup-potential-attention")]
    [InlineData("updates-preview")]
    [InlineData("updates-sensitive-preview")]
    [InlineData("interventions-recommended")]
    [InlineData("cpu-usage")]
    [InlineData("resources-cpu-sustained")]
    [InlineData("memory-usage")]
    [InlineData("resources-memory-high")]
    [InlineData("process-memory")]
    [InlineData("resources-heavy-processes")]
    [InlineData("applications-unknown")]
    [InlineData("network-active-interface")]
    [InlineData("partial-error-C:")]
    public void T8_Scan_priority_gives_an_action_or_explains_inaction(string id)
    {
        var point = new PriorityPoint(id, "Titre", "7 Go", 0)
        {
            Source = PrioritySource.Scan,
            MeasuredAt = new DateTimeOffset(2026, 12, 15, 10, 30, 0, TimeSpan.Zero)
        };
        var item = HomePriorityCatalog.For(point, TimeZoneInfo.Utc);

        var separator = item.Text.IndexOf(" : ", StringComparison.Ordinal);
        Assert.True(separator >= 0, item.Text);
        var advice = item.Text[(separator + 3)..];
        Assert.DoesNotContain("vérifiez-les", item.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("surveill", item.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(@"\b[Vv]érifier\b", advice);
        Assert.Matches(new Regex(@"\b(rien à faire|ouvrez|redémarrez|relancez|fermez|regardez|déplacez|supprimez|lancez|cochez|lisez|vérifiez|utilisez|installez|désinstallez|libérez)\b",
            RegexOptions.IgnoreCase), advice);

        if (id == "partial-error-C:")
        {
            Assert.Equal("Voir le rapport", item.Button);
            Assert.Equal("Rapport du scan", item.Destination);
        }
    }

    [Fact]
    public void T9_Priority_navigation_includes_the_last_scan_report()
    {
        var root = TestRepositoryRoot.FindRepositoryRoot();
        var source = File.ReadAllText(Path.Combine(root, "src", "Virgil.App", "MainWindow.xaml.cs"));

        Assert.Contains("case \"Rapport du scan\": ShowLastScanReport(); break;", source, StringComparison.Ordinal);
        Assert.Contains("private void ShowLastScanReport()", source, StringComparison.Ordinal);
        Assert.Contains("case \"Priorités\":", source, StringComparison.Ordinal);
    }
}
