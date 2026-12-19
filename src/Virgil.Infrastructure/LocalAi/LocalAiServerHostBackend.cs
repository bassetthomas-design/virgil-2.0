using Virgil.Core.LocalAi;

namespace Virgil.Infrastructure.LocalAi;

/// <summary>Adapts the existing server host to the assistant's chat backend.</summary>
public sealed class LocalAiServerHostBackend(LocalAiServerHost host) : ILocalAiChatBackend
{
    private readonly LocalAiServerHost _host = host ?? throw new ArgumentNullException(nameof(host));

    /// <inheritdoc />
    public Task<LocalAiAnswer> AskAsync(
        IReadOnlyList<LocalAiChatMessage> messages,
        CancellationToken ct)
    {
        return _host.AskAsync(messages, ct);
    }
}
