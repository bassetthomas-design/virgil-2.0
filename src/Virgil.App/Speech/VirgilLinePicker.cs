using Virgil.App.ViewModels;
using Virgil.Contracts;

namespace Virgil.App.Speech;

/// <summary>Une instance par propriétaire ; un compteur indépendant par liste.</summary>
public sealed class VirgilLinePicker(TimeProvider clock)
{
    private readonly Dictionary<string, long> _counts = new(StringComparer.Ordinal);
    public string Pick(string list)
    {
        var lines = ResolveLines(list);
        var count = _counts.GetValueOrDefault(list);
        _counts[list] = count + 1;
        return lines[(int)((clock.GetLocalNow().DayOfYear + count) % lines.Length)];
    }

    private static string[] ResolveLines(string list)
    {
        var original = VirgilLines.Lists[list];
        var tone = VirgilToneState.Current;
        if (list == "Welcome")
        {
            return tone switch
            {
                VirgilTone.Sobre => VirgilToneLines.Lists["WelcomeSober"],
                VirgilTone.Taquin => VirgilToneLines.Lists["WelcomeTaquin"],
                _ => original
            };
        }

        const string humour = "Humour";
        if (!list.EndsWith(humour, StringComparison.Ordinal)) return original;
        var prefix = list[..^humour.Length];
        return tone switch
        {
            VirgilTone.Sobre => VirgilLines.Lists[prefix + "Sober"],
            VirgilTone.Taquin => VirgilToneLines.Lists[prefix + "Taquin"],
            _ => original
        };
    }

    public string PickRunning(bool humourAllowed) => Pick(humourAllowed ? "RunningHumour" : "RunningSober");
    public string PickFinal(OperationFinalState state, bool humourAllowed) => Pick(state switch
    {
        OperationFinalState.Succeeded => humourAllowed ? "SucceededHumour" : "SucceededSober",
        OperationFinalState.NeedsReview => "NeedsReview",
        OperationFinalState.Failed => "Failed",
        OperationFinalState.Cancelled => humourAllowed ? "CancelledHumour" : "CancelledSober",
        _ => humourAllowed ? "NeutralHumour" : "NeutralSober"
    });
}
