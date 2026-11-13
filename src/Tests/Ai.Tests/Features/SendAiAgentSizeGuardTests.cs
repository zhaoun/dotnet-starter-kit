using System.Text.Json;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai.Features.v1.Ai.SendAiAgent;

namespace Ai.Tests.Features;

/// <summary>
/// The deleted SendAiMessageRequestValidator enforced a content bound. These pin its replacement,
/// so an oversized prompt cannot reach the provider and be billed.
/// </summary>
public sealed class SendAiAgentSizeGuardTests
{
    [Fact]
    public void GuardSize_Should_Reject_Content_Over_The_Column_Bound()
    {
        string body = $$"""{"messages":[{"role":"user","content":"{{new string('x', 32769)}}"}]}""";
        using JsonDocument document = JsonDocument.Parse(body);

        CustomException ex = Should.Throw<CustomException>(
            () => SendAiAgentEndpoint.GuardSize(body, document.RootElement));

        ex.StatusCode.ShouldBe(System.Net.HttpStatusCode.BadRequest);
        ex.MessageKey.ShouldBe("Ai.MessageTooLong");
    }

    [Fact]
    public void GuardSize_Should_Accept_Content_At_The_Bound()
    {
        string body = $$"""{"messages":[{"role":"user","content":"{{new string('x', 32768)}}"}]}""";
        using JsonDocument document = JsonDocument.Parse(body);

        Should.NotThrow(() => SendAiAgentEndpoint.GuardSize(body, document.RootElement));
    }

    [Fact]
    public void GuardSize_Should_Reject_An_Oversized_Envelope()
    {
        string body = new('x', (1024 * 1024) + 1);
        using JsonDocument document = JsonDocument.Parse("""{"messages":[]}""");

        CustomException ex = Should.Throw<CustomException>(
            () => SendAiAgentEndpoint.GuardSize(body, document.RootElement));

        ex.StatusCode.ShouldBe(System.Net.HttpStatusCode.BadRequest);
        ex.MessageKey.ShouldBe("Ai.RequestTooLarge");
    }

    [Fact]
    public void GuardSize_Should_Ignore_A_Run_Without_Messages()
    {
        // A continuation run carries its answers in resume, not messages.
        const string body = """{"messages":[],"resume":[{"interruptId":"ficc_call-1"}]}""";
        using JsonDocument document = JsonDocument.Parse(body);

        Should.NotThrow(() => SendAiAgentEndpoint.GuardSize(body, document.RootElement));
    }
}