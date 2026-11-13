using FSH.Modules.Ai.Domain;

namespace Ai.Tests.Domain;

/// <summary>
/// The access rows persist their lists as one CSV column. Normalization (trim, dedupe, sort) has to
/// happen in the entity so every write path stores the same canonical form, and the split has to
/// survive an empty list — that is the "disabled" state, not a missing row.
/// </summary>
public sealed class AiModelAccessEntitiesTests
{
    [Fact]
    public void TenantSettings_Should_Normalize_The_List_On_Create()
    {
        var row = AiTenantModelSettings.Create([" b ", "a", "B", ""], " a ");

        row.AllowedModelsCsv.ShouldBe("a,b");
        row.GetAllowedModels().ShouldBe(new[] { "a", "b" });
        row.DefaultModel.ShouldBe("a");
    }

    [Fact]
    public void TenantSettings_Should_Store_An_Empty_List_As_Disabled()
    {
        var row = AiTenantModelSettings.Create([], null);

        row.AllowedModelsCsv.ShouldBe(string.Empty);
        row.GetAllowedModels().ShouldBeEmpty();
        row.DefaultModel.ShouldBeNull();
    }

    [Fact]
    public void TenantSettings_Update_Should_Replace_The_List_And_Stamp_UpdatedAt()
    {
        var row = AiTenantModelSettings.Create(["a"], "a");
        row.Update(["b", "c"], null);

        row.GetAllowedModels().ShouldBe(new[] { "b", "c" });
        row.DefaultModel.ShouldBeNull();
        row.UpdatedAtUtc.ShouldNotBeNull();
    }

    [Fact]
    public void UserAccess_Should_Require_A_User()
    {
        Should.Throw<ArgumentException>(() => AiUserModelAccess.Create(Guid.Empty, ["a"]));
    }

    [Fact]
    public void UserAccess_Should_Normalize_And_Update()
    {
        Guid userId = Guid.CreateVersion7();
        var row = AiUserModelAccess.Create(userId, [" b ", "a", "A"]);

        row.UserId.ShouldBe(userId);
        row.GetAllowedModels().ShouldBe(new[] { "a", "b" });

        row.Update([]);
        row.GetAllowedModels().ShouldBeEmpty();
        row.UpdatedAtUtc.ShouldNotBeNull();
    }

    [Fact]
    public void PinModel_Should_Trim_And_Stamp()
    {
        var conversation = AiConversation.Create("t", Guid.CreateVersion7());
        conversation.PinModel(" model-b ");

        conversation.ModelId.ShouldBe("model-b");
        conversation.UpdatedAtUtc.ShouldNotBeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void PinModel_Should_Reject_Blank(string modelId)
    {
        var conversation = AiConversation.Create("t", Guid.CreateVersion7());
        Should.Throw<ArgumentException>(() => conversation.PinModel(modelId));
    }
}