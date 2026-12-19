using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Virgil.Core.LocalAi;

namespace Virgil.Infrastructure.LocalAi;

public sealed class LocalAiHttpClient : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ChatTimeout = TimeSpan.FromSeconds(180);
    private readonly HttpClient _client;
    private readonly string _apiKey;

    public LocalAiHttpClient(int port, string apiKey)
        : this(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(5)
        }, port, apiKey)
    {
    }

    /// <summary>Constructeur pour les tests avec un gestionnaire HTTP injecté.</summary>
    public LocalAiHttpClient(HttpMessageHandler handler, int port, string apiKey)
    {
        _apiKey = apiKey ?? throw new ArgumentNullException(nameof(apiKey));
        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }

        _client = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + "/"),
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    public async Task<bool> WaitUntilHealthyAsync(TimeSpan timeout, Func<bool> processExited, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(processExited);
        ct.ThrowIfCancellationRequested();
        if (timeout <= TimeSpan.Zero) return false;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        try
        {
            while (!processExited())
            {
                deadline.Token.ThrowIfCancellationRequested();
                var healthy = await CheckHealthAsync(deadline.Token).ConfigureAwait(false);
                deadline.Token.ThrowIfCancellationRequested();
                if (processExited()) return false;
                if (healthy) return true;

                await Task.Delay(PollInterval, deadline.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            return false;
        }

        ct.ThrowIfCancellationRequested();
        return false;
    }

    private async Task<bool> CheckHealthAsync(CancellationToken ct)
    {
        try
        {
            using var response = await _client.GetAsync("health", HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return false;
            }

            using var body = await ReadJsonAsync(response, ct).ConfigureAwait(false);
            return body.RootElement.ValueKind == JsonValueKind.Object
                && body.RootElement.TryGetProperty("status", out var status)
                && status.ValueKind == JsonValueKind.String && status.ValueEquals("ok");
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException)
        {
            return false;
        }
    }

    public async Task<LocalAiAnswer> AskAsync(IReadOnlyList<LocalAiChatMessage> messages, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(messages);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(ChatTimeout);
        try
        {
            ct.ThrowIfCancellationRequested();
            using var request = new HttpRequestMessage(HttpMethod.Post, "v1/chat/completions");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
            request.Content = JsonContent.Create(new
            {
                messages = messages.Select(message => new { role = message.Role, content = message.Content }),
                temperature = 0.3,
                max_tokens = 512,
                stream = false
            });

            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return Failed(LocalAiServerFailure.Unauthorized);
            }
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return Failed(LocalAiServerFailure.BadResponse);
            }

            using var body = await ReadJsonAsync(response, deadline.Token).ConfigureAwait(false);
            var text = body.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
            deadline.Token.ThrowIfCancellationRequested();
            return string.IsNullOrEmpty(text)
                ? Failed(LocalAiServerFailure.BadResponse)
                : new LocalAiAnswer(LocalAiServerFailure.None, text, string.Empty);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Failed(LocalAiServerFailure.Cancelled);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or OperationCanceledException or TimeoutException)
        {
            return Failed(ct.IsCancellationRequested ? LocalAiServerFailure.Cancelled : LocalAiServerFailure.NotReady);
        }
        catch (Exception)
        {
            // Return fixed messages even if a transport or parser exception includes request data.
            return Failed(LocalAiServerFailure.BadResponse);
        }
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
    }

    private static LocalAiAnswer Failed(LocalAiServerFailure failure) => new(failure, null, LocalAiServerMessages.For(failure));

    public void Dispose() => _client.Dispose();
}
