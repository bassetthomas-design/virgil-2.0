using System.Net;
using System.Net.Http;
using System.Text.Json;
using Virgil.Core.LocalAi;
using Virgil.Infrastructure.LocalAi;
using Xunit;

namespace Virgil.Tests;

public sealed class LocalAiHttpClientTests
{
    private const int Port = 49152;
    private const string ApiKey = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string HealthyJson = """{"status":"ok"}""";
    private static readonly LocalAiChatMessage[] Messages = [new("system", "instructions"), new("user", "question")];

    [Fact]
    public async Task HealthChecksTheLoopbackEndpointWithoutAuthorization()
    {
        var calls = 0;
        using var client = Create((request, _) =>
        {
            calls++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal($"http://127.0.0.1:{Port}/health", request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Headers.Authorization);
            return Task.FromResult(Response(HealthyJson));
        });

        Assert.True(await client.WaitUntilHealthyAsync(TimeSpan.FromSeconds(5), () => false, default));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(503, "")]
    [InlineData(200, "malformed")]
    [InlineData(200, "[]")]
    [InlineData(200, """{"status":5}""")]
    public async Task HealthRetriesAfterUnavailableOrInvalidResponses(int status, string body)
    {
        var calls = 0;
        using var client = Create((_, _) => Task.FromResult(++calls == 1
            ? Response(body, (HttpStatusCode)status)
            : Response(HealthyJson)));

        Assert.True(await client.WaitUntilHealthyAsync(TimeSpan.FromSeconds(5), () => false, default));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task HealthRetriesAfterAConnectionFailure()
    {
        var calls = 0;
        using var client = Create((_, _) => ++calls == 1
            ? Task.FromException<HttpResponseMessage>(new HttpRequestException())
            : Task.FromResult(Response(HealthyJson)));

        Assert.True(await client.WaitUntilHealthyAsync(TimeSpan.FromSeconds(5), () => false, default));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task HealthReturnsFalseWhenUnavailableAtTheDeadline()
    {
        using var client = Create((_, _) => Task.FromResult(Response("", HttpStatusCode.ServiceUnavailable)));

        Assert.False(await client.WaitUntilHealthyAsync(TimeSpan.FromMilliseconds(100), () => false, default));
    }

    [Fact]
    public async Task HealthStopsWithoutARequestIfTheProcessAlreadyExited()
    {
        using var client = Create((_, _) => throw new InvalidOperationException("Unexpected request."));
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(2));

        Assert.False(await client.WaitUntilHealthyAsync(TimeSpan.FromMinutes(3), () => true, guard.Token));
    }

    [Fact]
    public async Task HealthPropagatesCallerCancellation()
    {
        using var cancel = new CancellationTokenSource();
        using var client = Create((_, ct) =>
        {
            cancel.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(ct);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.WaitUntilHealthyAsync(TimeSpan.FromSeconds(5), () => false, cancel.Token));
    }

    [Fact]
    public async Task ChatPostsOnlyTheExpectedFieldsAndReturnsTheContent()
    {
        string? endpoint = null;
        string? header = null;
        HttpMethod? method = null;
        string? requestBody = null;
        using var client = Create(async (request, ct) =>
        {
            endpoint = request.RequestUri!.AbsoluteUri;
            header = request.Headers.Authorization?.ToString();
            method = request.Method;
            requestBody = await request.Content!.ReadAsStringAsync(ct);
            return Response("""{"choices":[{"message":{"content":" hello "}},{"message":{"content":"later"}}]}""");
        });

        var answer = await client.AskAsync(Messages, default);

        Assert.True(answer.Succeeded);
        Assert.Equal(" hello ", answer.Text);
        Assert.Empty(answer.Message);
        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal($"http://127.0.0.1:{Port}/v1/chat/completions", endpoint);
        Assert.Equal($"Bearer {ApiKey}", header);
        Assert.NotNull(requestBody);
        using var json = JsonDocument.Parse(requestBody);
        var root = json.RootElement;
        Assert.Equal(new[] { "max_tokens", "messages", "stream", "temperature" },
            root.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(512, root.GetProperty("max_tokens").GetInt32());
        Assert.Equal(0.3, root.GetProperty("temperature").GetDouble());
        Assert.False(root.GetProperty("stream").GetBoolean());
        Assert.Collection(root.GetProperty("messages").EnumerateArray(),
            item => AssertMessage(item, Messages[0]), item => AssertMessage(item, Messages[1]));
    }

    [Theory]
    [InlineData(401, LocalAiServerFailure.Unauthorized)]
    [InlineData(403, LocalAiServerFailure.Unauthorized)]
    [InlineData(500, LocalAiServerFailure.BadResponse)]
    [InlineData(302, LocalAiServerFailure.BadResponse)]
    public async Task ChatMapsStatusAndIgnoresErrorBodies(int status, LocalAiServerFailure expected)
    {
        using var client = Create((_, _) => Task.FromResult(Response(ApiKey, (HttpStatusCode)status)));

        AssertFailure(expected, await client.AskAsync(Messages, default));
    }

    [Theory]
    [InlineData("not-json")]
    [InlineData("{}")]
    [InlineData("""{"choices":[]}""")]
    [InlineData("""{"choices":[{"message":{"content":null}}]}""")]
    [InlineData("""{"choices":[{"message":{"content":""}}]}""")]
    public async Task ChatRejectsMalformedJsonAndMissingOrEmptyContent(string reply)
    {
        using var client = Create((_, _) => Task.FromResult(Response(reply)));

        AssertFailure(LocalAiServerFailure.BadResponse, await client.AskAsync(Messages, default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChatSuppressesTransportExceptionDetails(bool timeout)
    {
        Exception failure = timeout ? new TaskCanceledException(ApiKey) : new HttpRequestException(ApiKey);
        using var client = Create((_, _) => Task.FromException<HttpResponseMessage>(failure));

        AssertFailure(LocalAiServerFailure.NotReady, await client.AskAsync(Messages, default));
    }

    [Fact]
    public async Task ChatReportsCallerCancellation()
    {
        using var cancel = new CancellationTokenSource();
        using var client = Create((_, ct) =>
        {
            cancel.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(ct);
        });

        AssertFailure(LocalAiServerFailure.Cancelled, await client.AskAsync(Messages, cancel.Token));
    }

    private static void AssertFailure(LocalAiServerFailure expected, LocalAiAnswer answer)
    {
        Assert.False(answer.Succeeded);
        Assert.Equal(expected, answer.Failure);
        Assert.Null(answer.Text);
        Assert.Equal(LocalAiServerMessages.For(expected), answer.Message);
        Assert.DoesNotContain(ApiKey, answer.Message);
    }

    private static void AssertMessage(JsonElement item, LocalAiChatMessage expected)
    {
        Assert.Equal(new[] { "content", "role" }, item.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(expected.Role, item.GetProperty("role").GetString());
        Assert.Equal(expected.Content, item.GetProperty("content").GetString());
    }

    private static LocalAiHttpClient Create(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) =>
        new(new Handler(send), Port, ApiKey);

    private static HttpResponseMessage Response(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body) };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request, ct);
    }
}
