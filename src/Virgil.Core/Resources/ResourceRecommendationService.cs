using Virgil.Contracts;
using Virgil.Core.Scanning;

namespace Virgil.Core.Resources;

public sealed class ResourceRecommendationService
{
    public ResourceHealthLevel ClassifyMemory(double usedPercent)
    {
        return usedPercent switch
        {
            < 0 => ResourceHealthLevel.Unknown,
            < 70 => ResourceHealthLevel.Stable,
            < 85 => ResourceHealthLevel.Watch,
            < 95 => ResourceHealthLevel.InterventionRecommended,
            _ => ResourceHealthLevel.Critical
        };
    }

    public ResourceHealthLevel ClassifyCpu(IReadOnlyList<double> samples)
    {
        if (samples.Count == 0)
        {
            return ResourceHealthLevel.Unknown;
        }

        var average = samples.Average();
        var sustainedCriticalSamples = samples.Count(value => value >= 95);
        if (average >= 95 && sustainedCriticalSamples >= 2)
        {
            return ResourceHealthLevel.Critical;
        }

        if (average >= 85)
        {
            return ResourceHealthLevel.InterventionRecommended;
        }

        if (average >= 70 || samples.Max() >= 95)
        {
            return ResourceHealthLevel.Watch;
        }

        return ResourceHealthLevel.Stable;
    }

    public ResourceHealthLevel ClassifyUptime(TimeSpan uptime)
    {
        if (uptime < TimeSpan.Zero)
        {
            return ResourceHealthLevel.Unknown;
        }

        if (uptime >= TimeSpan.FromDays(7))
        {
            return ResourceHealthLevel.InterventionRecommended;
        }

        return uptime >= TimeSpan.FromDays(3)
            ? ResourceHealthLevel.Watch
            : ResourceHealthLevel.Stable;
    }

    public ResourceHealthLevel Overall(params ResourceHealthLevel[] levels)
    {
        var known = levels.Where(level => level != ResourceHealthLevel.Unknown).ToList();
        return known.Count == 0 ? ResourceHealthLevel.Unknown : known.Max();
    }

    public IReadOnlyList<string> BuildRecommendations(
        ResourceHealthLevel cpu,
        ResourceHealthLevel memory,
        TimeSpan uptime,
        IReadOnlyList<ProcessResourceInfo> processes)
    {
        var recommendations = new List<string>();

        if (cpu >= ResourceHealthLevel.InterventionRecommended)
        {
            recommendations.Add(ScanAdvice.CpuHigh);
        }
        else if (cpu == ResourceHealthLevel.Watch)
        {
            recommendations.Add(ScanAdvice.CpuBusy);
        }

        if (memory >= ResourceHealthLevel.InterventionRecommended)
        {
            recommendations.Add(ScanAdvice.MemoryHigh);
        }
        else if (memory == ResourceHealthLevel.Watch)
        {
            recommendations.Add(ScanAdvice.MemoryNormal);
        }

        if (uptime >= TimeSpan.FromDays(7))
        {
            recommendations.Add(ScanAdvice.UptimeWeek);
        }
        else if (uptime >= TimeSpan.FromDays(3))
        {
            recommendations.Add(ScanAdvice.UptimeFewDays);
        }

        if (processes.Any(process => process.Status == ProcessResourceStatus.Heavy))
        {
            recommendations.Add(ScanAdvice.HeavyProcesses);
        }

        return recommendations.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
