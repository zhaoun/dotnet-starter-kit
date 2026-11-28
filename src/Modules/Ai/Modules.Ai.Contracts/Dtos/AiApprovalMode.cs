namespace FSH.Modules.Ai.Contracts.Dtos;

/// <summary>Controls whether tool approval interrupts are surfaced for this conversation.</summary>
public enum AiApprovalMode
{
    AskEveryTime = 0,
    AutoApprove = 1,
}
