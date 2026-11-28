using Ai.Tests.Support;
using FSH.Modules.Ai.Contracts.v1.Ai.Settings;
using FSH.Modules.Ai.Platform.Features.v1.Ai.Settings;
using Shouldly;
using Xunit;

namespace Ai.Tests.Features.PlatformSettings;

public sealed class AiOperatorSettingsValidatorTests
{
    private readonly UpdateAiOperatorSettingsCommandValidator _validator = new(
        AiPlatformResourcesLocalizerFactory.Create());

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(50)]
    public void Validate_Should_Allow_Null_Or_A_Value_Inside_The_Configured_Range(int? maxIterations)
    {
        var result = _validator.Validate(new UpdateAiOperatorSettingsCommand(maxIterations));

        result.IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(51)]
    public void Validate_Should_Reject_A_Value_Outside_The_Configured_Range(int maxIterations)
    {
        var result = _validator.Validate(new UpdateAiOperatorSettingsCommand(maxIterations));

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.PropertyName == nameof(UpdateAiOperatorSettingsCommand.MaxIterations));
    }
}
