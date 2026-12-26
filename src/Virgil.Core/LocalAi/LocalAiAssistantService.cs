using Virgil.Contracts;
using Virgil.Core.Reports;

namespace Virgil.Core.LocalAi;

/// <summary>Accepts a prepared conversation and returns the local server's answer.</summary>
public interface ILocalAiChatBackend
{
    /// <summary>Submits the prepared system and user messages.</summary>
    /// <param name="messages">The conversation in the order expected by the local server.</param>
    /// <param name="ct">The token that controls cancellation of the request.</param>
    /// <returns>The server's answer or its localized failure message.</returns>
    Task<LocalAiAnswer> AskAsync(IReadOnlyList<LocalAiChatMessage> messages, CancellationToken ct);
}

/// <summary>The outcome of a report question and the text suitable for display.</summary>
/// <param name="Succeeded">Whether the answer passed the output filter.</param>
/// <param name="Text">The approved answer or a localized explanation of the failure.</param>
/// <param name="ServerFailure">The server failure, if the request reached the server and failed.</param>
/// <param name="FilterReason">The reason the question or answer was rejected.</param>
public sealed record LocalAiAssistantReply(
    bool Succeeded,
    string Text,
    LocalAiServerFailure ServerFailure,
    LocalAiFilterReason FilterReason);

/// <summary>
/// Answers questions about the supplied reports through the local chat backend.
/// The supplied report entries are treated as read-only inputs.
/// </summary>
/// <param name="backend">The transport used to submit the prepared conversation.</param>
/// <param name="sanitizer">The report sanitizer. The context builder supplies the default when omitted.</param>
/// <param name="toneSource">Reads the current tone when a question is submitted.</param>
public sealed class LocalAiAssistantService(
    ILocalAiChatBackend backend,
    IReportSanitizer? sanitizer = null,
    Func<string?>? toneSource = null)
{
    /// <summary>The reply shown when the question contains only whitespace.</summary>
    public const string EmptyQuestionMessage = "Veuillez saisir une question avant d’interroger Virgil.";

    private readonly ILocalAiChatBackend _backend = backend ?? throw new ArgumentNullException(nameof(backend));
    private readonly IReportSanitizer? _sanitizer = sanitizer;

    /// <summary>
    /// Builds the conversation from sanitized reports and returns an answer after applying the output filter.
    /// </summary>
    /// <param name="reports">The report history available to the assistant.</param>
    /// <param name="userQuestion">The question to submit alongside the report context.</param>
    /// <param name="ct">The cancellation token forwarded to the local backend.</param>
    /// <param name="previousTurns">The approved prior exchanges, oldest first.</param>
    /// <returns>
    /// An approved answer, a localized server failure, or the safe fallback for a rejected question or answer.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="reports"/> is null.</exception>
    /// <remarks>
    /// The output filter receives the same report context as the prompt.
    /// Server failures retain their original category and localized message.
    /// </remarks>
    public async Task<LocalAiAssistantReply> AskAsync(
        IReadOnlyList<ReportEntry> reports,
        string userQuestion,
        CancellationToken ct,
        IReadOnlyList<LocalAiConversationExchange>? previousTurns = null)
    {
        ArgumentNullException.ThrowIfNull(reports);
        if (string.IsNullOrWhiteSpace(userQuestion))
        {
            return new LocalAiAssistantReply(
                Succeeded: false,
                Text: EmptyQuestionMessage,
                ServerFailure: LocalAiServerFailure.None,
                FilterReason: LocalAiFilterReason.Empty);
        }

        var context = LocalAiReportContextBuilder.Build(reports, _sanitizer);
        var messages = LocalAiPrompt.BuildMessages(context, userQuestion, reports.Count == 0, previousTurns, toneSource?.Invoke());
        var answer = await _backend.AskAsync(messages, ct).ConfigureAwait(false);

        if (!answer.Succeeded)
        {
            return new LocalAiAssistantReply(
                Succeeded: false,
                Text: answer.Message,
                ServerFailure: answer.Failure,
                FilterReason: LocalAiFilterReason.None);
        }

        var decision = LocalAiOutputFilter.Evaluate(answer.Text, context, userQuestion);
        return new LocalAiAssistantReply(
            Succeeded: decision.Allowed,
            Text: decision.SafeText,
            ServerFailure: LocalAiServerFailure.None,
            FilterReason: decision.Reason);
    }
}
