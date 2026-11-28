using FSH.Modules.Ai.Contracts.Dtos;
using Mediator;

namespace FSH.Modules.Ai.Contracts.v1.Ai.Settings;

public sealed record GetAiOperatorSettingsQuery : IQuery<AiOperatorSettingsDto>;

/// <summary>Null restores the deployment-configured default (appsettings or Ai__MaxIterations).</summary>
public sealed record UpdateAiOperatorSettingsCommand(int? MaxIterations) : ICommand<AiOperatorSettingsDto>;
