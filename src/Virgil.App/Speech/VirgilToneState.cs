using Virgil.Contracts;

namespace Virgil.App.Speech;

public static class VirgilToneState
{
    private static volatile string _current = VirgilTone.Default;

    public static string Current => _current;

    public static void Set(string? tone) => _current = VirgilTone.Normalize(tone);
}
