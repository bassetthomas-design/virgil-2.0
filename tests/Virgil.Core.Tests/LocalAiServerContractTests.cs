using System.Globalization;
using Virgil.Core.LocalAi;
using Xunit;

namespace Virgil.Tests;

public sealed class LocalAiServerContractTests
{
    private const string ApiKey = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public void BuildPassesEachArgumentInTheRequiredOrder()
    {
        const string model = @"E:\Virgil IA\model.gguf";
        string[] expected =
        [
            "--host", "127.0.0.1", "--port", "65535", "-m", model,
            "-c", "8192", "-ctk", "q8_0", "-ctv", "q8_0",
            "--no-repack", "-np", "1", "--api-key", ApiKey
        ];

        var arguments = LocalAiServerArguments.Build(model, 65535, ApiKey);

        Assert.Equal(expected, arguments);
        Assert.Equal(LocalAiPins.ContextSize.ToString(CultureInfo.InvariantCulture), arguments[7]);
    }

    [Fact]
    public void NewApiKeysHaveTheExpectedFormatAndAreFresh()
    {
        var first = LocalAiServerArguments.NewApiKey();
        var second = LocalAiServerArguments.NewApiKey();

        Assert.Matches("^[0-9a-f]{64}$", first);
        Assert.Matches("^[0-9a-f]{64}$", second);
        Assert.NotEqual(first, second);
    }

    [Theory]
    [InlineData("model.gguf", 0, ApiKey)]
    [InlineData("model.gguf", 70000, ApiKey)]
    [InlineData("", 8080, ApiKey)]
    [InlineData("  ", 8080, ApiKey)]
    [InlineData("model.gguf", 8080, "invalid-key-sensitive-value")]
    [InlineData("model.gguf", 8080, "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF")]
    public void InvalidLaunchArgumentsNeverDiscloseTheKey(string model, int port, string key)
    {
        var exception = Assert.Throws<ArgumentException>(() => LocalAiServerArguments.Build(model, port, key));

        Assert.DoesNotContain(key, exception.Message);
    }

    [Theory]
    [InlineData("system")]
    [InlineData("user")]
    [InlineData("assistant")]
    public void ChatMessageSupportsTheThreeRoles(string role)
    {
        var (actualRole, content) = new LocalAiChatMessage(role, "message");

        Assert.Equal(role, actualRole);
        Assert.Equal("message", content);
    }

    [Fact]
    public void UnknownRoleIsRejectedWhenCreatingOrCopyingAMessage()
    {
        Assert.Throws<ArgumentException>(() => new LocalAiChatMessage("tool", "message"));
        var message = new LocalAiChatMessage("user", "message");
        Assert.Throws<ArgumentException>(() => message with { Role = "tool" });
    }

    [Fact]
    public void EveryFailureHasAMessageAndSuccessHasAnEmptyMessage()
    {
        Assert.Empty(LocalAiServerMessages.For(LocalAiServerFailure.None));
        Assert.All(Enum.GetValues<LocalAiServerFailure>().Where(failure => failure != LocalAiServerFailure.None),
            failure => Assert.False(string.IsNullOrWhiteSpace(LocalAiServerMessages.For(failure))));
    }
}
