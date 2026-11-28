namespace FSH.Modules.Files.Contracts.v1.DTOs;

public enum FileRevisionStatus
{
    PendingUpload = 0,
    Available = 1,
    Quarantined = 2,
    Failed = 3,
}
