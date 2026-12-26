namespace Virgil.Contracts;

public static class VirgilTone
{
    public const string Sobre = "Sobre";
    public const string Taquin = "Taquin";
    public const string Cynique = "Cynique";
    public const string Default = Cynique;

    public static string Normalize(string? value) => FindKnown(value) ?? Default;

    public static bool IsKnown(string? value) => FindKnown(value) is not null;

    private static string? FindKnown(string? value)
    {
        var trimmed = value?.Trim();
        if (string.Equals(trimmed, Sobre, StringComparison.OrdinalIgnoreCase)) return Sobre;
        if (string.Equals(trimmed, Taquin, StringComparison.OrdinalIgnoreCase)) return Taquin;
        if (string.Equals(trimmed, Cynique, StringComparison.OrdinalIgnoreCase)) return Cynique;
        return null;
    }
}
