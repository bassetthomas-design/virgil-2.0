using System.Globalization;
using System.Security.Cryptography;

namespace Virgil.Core.LocalAi;

public enum LocalAiServerFailure
{
    None,
    RuntimeMissing,
    ModelMissing,
    StartFailed,
    NotReady,
    NotRunning,
    Unauthorized,
    BadResponse,
    Cancelled
}

/// <summary>A message in the local chat completion request.</summary>
public sealed record LocalAiChatMessage(string Role, string Content)
{
    private string _role = ValidateRole(Role);

    public string Role
    {
        get => _role;
        init => _role = ValidateRole(value);
    }

    private static string ValidateRole(string role)
    {
        if (role is not ("system" or "user" or "assistant"))
        {
            throw new ArgumentException("Unsupported chat message type.", nameof(Role));
        }

        return role;
    }
}

/// <summary>The generated text or a localized explanation of a failed request.</summary>
public sealed record LocalAiAnswer(LocalAiServerFailure Failure, string? Text, string Message)
{
    public bool Succeeded => Failure == LocalAiServerFailure.None;
}

public static class LocalAiServerMessages
{
    public const string RuntimeMissing =
        "Le serveur IA local est introuvable. Vérifiez que la clé USB ou le disque est bien branché, puis réessayez.";
    public const string ModelMissing =
        "Le modèle IA est introuvable. Vérifiez que la clé USB ou le disque est bien branché, puis réessayez.";
    public const string StartFailed =
        "Le serveur IA local n’a pas pu démarrer. Fermez les applications gourmandes en mémoire, puis réessayez.";
    public const string NotReady =
        "Le serveur IA local ne répond pas. Patientez quelques instants, puis réessayez.";
    public const string NotRunning =
        "Le serveur IA local n’est pas lancé. Relancez le module IA pour continuer.";
    public const string Unauthorized =
        "Le serveur IA local a refusé la demande. Relancez le module IA.";
    public const string BadResponse =
        "Réponse illisible du serveur IA local. Réessayez dans un instant.";
    public const string Cancelled = "Demande annulée.";

    public static string For(LocalAiServerFailure failure) => failure switch
    {
        LocalAiServerFailure.None => string.Empty,
        LocalAiServerFailure.RuntimeMissing => RuntimeMissing,
        LocalAiServerFailure.ModelMissing => ModelMissing,
        LocalAiServerFailure.StartFailed => StartFailed,
        LocalAiServerFailure.NotReady => NotReady,
        LocalAiServerFailure.NotRunning => NotRunning,
        LocalAiServerFailure.Unauthorized => Unauthorized,
        LocalAiServerFailure.BadResponse => BadResponse,
        LocalAiServerFailure.Cancelled => Cancelled,
        _ => throw new ArgumentOutOfRangeException(nameof(failure))
    };
}

public static class LocalAiServerArguments
{
    public const string ServerFileName = "llama-server.exe";

    public static string NewApiKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    public static IReadOnlyList<string> Build(string modelPath, int port, string apiKey)
    {
        if (string.IsNullOrWhiteSpace(modelPath))
        {
            throw new ArgumentException("A model path is required.", nameof(modelPath));
        }

        if (port is < 1 or > 65535)
        {
            throw new ArgumentException("Invalid server port.", nameof(port));
        }

        if (apiKey is null || apiKey.Length != 64 || apiKey.Any(character => character is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
        {
            throw new ArgumentException("Invalid credential.");
        }

        return
        [
            "--host", "127.0.0.1",
            "--port", port.ToString(CultureInfo.InvariantCulture),
            "-m", modelPath,
            "-c", LocalAiPins.ContextSize.ToString(CultureInfo.InvariantCulture),
            "-ctk", "q8_0", "-ctv", "q8_0",
            "--no-repack", "-np", "1", "--api-key", apiKey
        ];
    }
}
