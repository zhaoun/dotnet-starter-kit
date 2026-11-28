using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Domain;

namespace Ai.Tests.Domain;

public sealed class AiConversationTests
{
    private static readonly Guid Creator = Guid.CreateVersion7();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_Should_Use_The_Default_Title_When_None_Is_Given(string? title)
    {
        AiConversation conversation = AiConversation.Create(title, Creator);

        conversation.Title.ShouldBe(AiConversation.DefaultTitle);
    }

    [Fact]
    public void Create_Should_Trim_Title_And_Set_Active_Status_And_Timestamp()
    {
        DateTime before = DateTime.UtcNow;

        AiConversation conversation = AiConversation.Create("  Quarterly report  ", Creator);

        conversation.Title.ShouldBe("Quarterly report");
        conversation.Status.ShouldBe(AiConversationStatus.Active);
        conversation.CreatedByUserId.ShouldBe(Creator);
        conversation.UpdatedAtUtc.ShouldBeNull("nothing has happened to a brand-new conversation");
        conversation.CreatedAtUtc.ShouldBeGreaterThanOrEqualTo(before);
    }

    [Fact]
    public void Create_Should_Assign_A_Version7_Id()
    {
        AiConversation conversation = AiConversation.Create("t", Creator);

        conversation.Id.ShouldNotBe(Guid.Empty);
        conversation.Id.Version.ShouldBe(7,
            "version 7 embeds a creation timestamp, so ids sort by creation order — which is what a " +
            "default newest-first list depends on");
        AiConversation.Create("t", Creator).Id.ShouldNotBe(conversation.Id);
    }

    [Fact]
    public void Create_Should_Reject_An_Empty_Creator()
    {
        Should.Throw<ArgumentException>(() => AiConversation.Create("t", Guid.Empty))
            .ParamName.ShouldBe("createdByUserId");
    }

    [Fact]
    public void Messages_Should_Be_Empty_On_Create()
    {
        AiConversation.Create("t", Creator).Messages.ShouldBeEmpty();
    }

    [Fact]
    public void Create_Should_Pin_The_Supplied_ModelId()
    {
        AiConversation.Create("t", Creator, "gpt-4o-mini").ModelId.ShouldBe("gpt-4o-mini");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_Should_Leave_ModelId_Null_When_Blank(string? modelId)
    {
        AiConversation.Create("t", Creator, modelId).ModelId.ShouldBeNull();
    }

    [Fact]
    public void ApprovalMode_Should_Default_To_AskEveryTime_And_Be_Changeable()
    {
        AiConversation conversation = AiConversation.Create("t", Creator);
        conversation.ApprovalMode.ShouldBe(AiApprovalMode.AskEveryTime);

        conversation.SetApprovalMode(AiApprovalMode.AutoApprove);

        conversation.ApprovalMode.ShouldBe(AiApprovalMode.AutoApprove);
        conversation.UpdatedAtUtc.ShouldNotBeNull();
        AiConversation.Create("t", Creator, approvalMode: AiApprovalMode.AutoApprove)
            .ApprovalMode.ShouldBe(AiApprovalMode.AutoApprove);
    }

    [Fact]
    public void AddMessage_Should_Append_The_Row_And_Bump_UpdatedAtUtc()
    {
        AiConversation conversation = AiConversation.Create("t", Creator);

        Guid messageId = conversation.AddMessage(AiMessageRole.User, "  hello  ");

        AiMessage stored = conversation.Messages.ShouldHaveSingleItem();
        stored.Id.ShouldBe(messageId);
        stored.ConversationId.ShouldBe(conversation.Id);
        stored.Role.ShouldBe(AiMessageRole.User);
        stored.Content.ShouldBe("hello", "the aggregate trims what the caller sent");
        conversation.UpdatedAtUtc.ShouldNotBeNull();
    }

    [Fact]
    public void AddMessage_Should_Reject_Blank_Content()
    {
        AiConversation conversation = AiConversation.Create("t", Creator);

        Should.Throw<ArgumentException>(() =>
            conversation.AddMessage(AiMessageRole.User, "   "));
    }

    [Fact]
    public void Session_Resumption_Fields_Should_Start_Unset()
    {
        // A conversation that has never suspended an agent has nothing to resume, and a later slice
        // must be able to tell that apart from an empty payload.
        AiConversation conversation = AiConversation.Create("t", Creator);

        conversation.SessionState.ShouldBeNull();
        conversation.SessionContinuationId.ShouldBeNull();
        conversation.AgentFingerprint.ShouldBeNull();
        conversation.ProviderEndpointHash.ShouldBeNull();
    }
}
