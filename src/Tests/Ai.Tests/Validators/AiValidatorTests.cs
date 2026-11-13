using Ai.Tests.Support;
using FSH.Framework.Core.Context;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Features.v1.Ai.CreateAiConversation;
using FSH.Modules.Ai.Features.v1.Ai.DeleteAiConversation;
using FSH.Modules.Ai.Features.v1.Ai.GetAiUsage;
using FSH.Modules.Ai.Features.v1.Ai.GetAiPlatformUsage;
using FSH.Modules.Ai.Features.v1.Ai.ListAiConversations;
using FSH.Modules.Ai.Features.v1.Ai.ListAiMessages;
using FSH.Modules.Ai.Features.v1.Ai.UpdateAiConversation;
using FSH.Modules.Ai.Services;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Ai.Tests.Validators;

/// <summary>
/// The validators are what turn an out-of-range request into a 400 before the handler runs, and the
/// bounds here have to agree with the clamps inside the handlers — <c>MaxPageSize</c> is a shared
/// constant so the two cannot drift.
/// </summary>
public sealed class AiValidatorTests : IDisposable
{
    private AiDbContext? _db;

    public void Dispose() => _db?.Dispose();

    private CreateAiConversationCommandValidator CreateValidator(AiOptions? options = null)
    {
        IOptions<AiOptions> opts = Options.Create(options ?? new AiOptions());
        _db = new AiTestHarness().CreateContext();
        var currentUser = Substitute.For<ICurrentUser>();
        return new CreateAiConversationCommandValidator(
            opts,
            new AiModelAccessService(_db, currentUser, opts),
            AiResourcesLocalizerFactory.Create());
    }

    private static AiOptions ConfiguredCatalog() => new()
    {
        DefaultModel = "gpt-4o-mini",
        Providers =
        {
            ["openai"] = new AiProviderOptions { Endpoint = "https://api.provider.test/v1", ApiKey = "sk-test" },
            ["empty"] = new AiProviderOptions { Endpoint = "", ApiKey = "" },
        },
        Models =
        {
            ["gpt-4o-mini"] = new AiModelOptions { Provider = "openai", Model = "gpt-4o-mini", DisplayName = "GPT-4o mini" },
            ["empty-provider"] = new AiModelOptions { Provider = "empty", Model = "vendor-y" },
        },
    };

    [Fact]
    public async Task CreateAiConversation_Should_Allow_A_Null_Title()
    {
        var result = await CreateValidator()
            .ValidateAsync(new CreateAiConversationCommand(null));

        result.IsValid.ShouldBeTrue("an untitled conversation falls back to the default title");
    }

    [Fact]
    public async Task CreateAiConversation_Should_Allow_A_Title_At_The_Limit()
    {
        var result = await CreateValidator()
            .ValidateAsync(new CreateAiConversationCommand(new string('x', 200)));

        result.IsValid.ShouldBeTrue();
    }

    [Fact]
    public async Task CreateAiConversation_Should_Reject_A_Title_Over_The_Limit()
    {
        var result = await CreateValidator()
            .ValidateAsync(new CreateAiConversationCommand(new string('x', 201)));

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.PropertyName == nameof(CreateAiConversationCommand.Title));
    }

    [Fact]
    public async Task CreateAiConversation_Should_Allow_A_Null_ModelId()
    {
        var result = await CreateValidator(ConfiguredCatalog())
            .ValidateAsync(new CreateAiConversationCommand("t", null));

        result.IsValid.ShouldBeTrue("an unpinned conversation resolves the default model at send time");
    }

    [Fact]
    public async Task CreateAiConversation_Should_Allow_A_Configured_ModelId()
    {
        var result = await CreateValidator(ConfiguredCatalog())
            .ValidateAsync(new CreateAiConversationCommand("t", "gpt-4o-mini"));

        result.IsValid.ShouldBeTrue();
    }

    [Fact]
    public async Task CreateAiConversation_Should_Reject_An_Unknown_ModelId()
    {
        var result = await CreateValidator(ConfiguredCatalog())
            .ValidateAsync(new CreateAiConversationCommand("t", "ghost"));

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.PropertyName == nameof(CreateAiConversationCommand.ModelId));
    }

    [Fact]
    public async Task CreateAiConversation_Should_Reject_A_ModelId_Whose_Provider_Is_Unconfigured()
    {
        // The model exists but its provider has no endpoint/key — a 400 here, not a 503 at send time.
        var result = await CreateValidator(ConfiguredCatalog())
            .ValidateAsync(new CreateAiConversationCommand("t", "empty-provider"));

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.PropertyName == nameof(CreateAiConversationCommand.ModelId));
    }

    [Fact]
    public void ListAiConversations_Should_Accept_The_Default_Page()
    {
        var result = new ListAiConversationsQueryValidator().Validate(new ListAiConversationsQuery());

        result.IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ListAiConversations_Should_Reject_A_Page_Number_Below_One(int pageNumber)
    {
        var result = new ListAiConversationsQueryValidator()
            .Validate(new ListAiConversationsQuery { PageNumber = pageNumber });

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.PropertyName == nameof(ListAiConversationsQuery.PageNumber));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(ListAiConversationsQueryValidator.MaxPageSize + 1)]
    public void ListAiConversations_Should_Reject_A_Page_Size_Outside_The_Bounds(int pageSize)
    {
        var result = new ListAiConversationsQueryValidator()
            .Validate(new ListAiConversationsQuery { PageSize = pageSize });

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.PropertyName == nameof(ListAiConversationsQuery.PageSize));
    }

    [Fact]
    public void ListAiConversations_Should_Reject_An_Oversized_Search_Term()
    {
        var result = new ListAiConversationsQueryValidator()
            .Validate(new ListAiConversationsQuery { Search = new string('x', 201) });

        result.IsValid.ShouldBeFalse();
    }

    [Fact]
    public void DeleteAiConversation_Should_Reject_An_Empty_Id()
    {
        var result = new DeleteAiConversationCommandValidator()
            .Validate(new DeleteAiConversationCommand(Guid.Empty));

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.PropertyName == nameof(DeleteAiConversationCommand.ConversationId));
    }

    [Fact]
    public void DeleteAiConversation_Should_Accept_A_Real_Id()
    {
        var result = new DeleteAiConversationCommandValidator()
            .Validate(new DeleteAiConversationCommand(Guid.CreateVersion7()));

        result.IsValid.ShouldBeTrue();
    }

    [Fact]
    public void GetAiUsage_Should_Accept_An_Open_Window()
    {
        var result = new GetAiUsageQueryValidator().Validate(new GetAiUsageQuery());

        result.IsValid.ShouldBeTrue("an unbounded request defaults to the last 30 days in the handler");
    }

    [Fact]
    public void GetAiUsage_Should_Accept_A_Window_At_The_Limit()
    {
        var from = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var result = new GetAiUsageQueryValidator()
            .Validate(new GetAiUsageQuery(from, from.AddDays(GetAiUsageQueryValidator.MaxWindowDays - 1)));

        result.IsValid.ShouldBeTrue();
    }

    [Fact]
    public void GetAiUsage_Should_Reject_A_Reversed_Window()
    {
        var from = new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc);
        var result = new GetAiUsageQueryValidator()
            .Validate(new GetAiUsageQuery(from, from.AddDays(-1)));

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.PropertyName == nameof(GetAiUsageQuery.ToUtc));
    }

    [Fact]
    public void GetAiUsage_Should_Reject_An_Empty_Window()
    {
        var moment = new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc);
        var result = new GetAiUsageQueryValidator().Validate(new GetAiUsageQuery(moment, moment));

        result.IsValid.ShouldBeFalse();
    }

    [Fact]
    public void GetAiUsage_Should_Reject_A_Window_Wider_Than_The_Ledger_Will_Scan()
    {
        var from = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var result = new GetAiUsageQueryValidator()
            .Validate(new GetAiUsageQuery(from, from.AddDays(GetAiUsageQueryValidator.MaxWindowDays + 1)));

        result.IsValid.ShouldBeFalse();
    }

    [Fact]
    public void GetAiUsage_Should_Accept_A_Half_Open_Window()
    {
        new GetAiUsageQueryValidator()
            .Validate(new GetAiUsageQuery(FromUtc: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)))
            .IsValid.ShouldBeTrue();
    }

    [Fact]
    public void UpdateAiConversation_Should_Reject_A_Supplied_Blank_Title()
    {
        // Rename throws on blank input, so without this rule a whitespace title is a 500 not a 400.
        new UpdateAiConversationCommandValidator()
            .Validate(new UpdateAiConversationCommand(Guid.CreateVersion7(), "   "))
            .IsValid.ShouldBeFalse();
    }

    [Fact]
    public void UpdateAiConversation_Should_Accept_A_Status_Only_Change()
    {
        new UpdateAiConversationCommandValidator()
            .Validate(new UpdateAiConversationCommand(Guid.CreateVersion7(), null, AiConversationStatus.Archived))
            .IsValid.ShouldBeTrue();
    }

    [Fact]
    public void UpdateAiConversation_Should_Reject_An_Out_Of_Range_Status()
    {
        new UpdateAiConversationCommandValidator()
            .Validate(new UpdateAiConversationCommand(Guid.CreateVersion7(), null, (AiConversationStatus)99))
            .IsValid.ShouldBeFalse();
    }

    [Fact]
    public void ListAiMessages_Should_Reject_An_Empty_Conversation_Id()
    {
        new ListAiMessagesQueryValidator()
            .Validate(new ListAiMessagesQuery { ConversationId = Guid.Empty })
            .IsValid.ShouldBeFalse();
    }

    [Fact]
    public void GetAiPlatformUsage_Should_Accept_An_Open_Window()
    {
        new GetAiPlatformUsageQueryValidator().Validate(new GetAiPlatformUsageQuery())
            .IsValid.ShouldBeTrue("an unbounded request defaults to the last 30 days in the handler");
    }

    [Fact]
    public void GetAiPlatformUsage_Should_Reject_A_Reversed_Window()
    {
        var from = new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc);
        var result = new GetAiPlatformUsageQueryValidator()
            .Validate(new GetAiPlatformUsageQuery(from, from.AddDays(-1)));

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.PropertyName == nameof(GetAiPlatformUsageQuery.ToUtc));
    }

    [Fact]
    public void GetAiPlatformUsage_Should_Reject_A_Window_Wider_Than_The_Ledger_Will_Scan()
    {
        var from = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        new GetAiPlatformUsageQueryValidator()
            .Validate(new GetAiPlatformUsageQuery(from, from.AddDays(GetAiPlatformUsageQueryValidator.MaxWindowDays + 1)))
            .IsValid.ShouldBeFalse();
    }
}
