import { apiFetch } from "@/lib/api-client";

// Mirrors FSH.Modules.Private.Owner.Contracts.Dtos.DeploymentInfoDto.
export type DeploymentInfo = {
  productVersion: string;
  informationalVersion: string;
  runtimeVersion: string;
  operatingSystem: string;
  databaseProvider: string;
  databaseName?: string | null;
  coreMigrationsAssembly: string;
  smtpConfigured: boolean;
  mailFrom?: string | null;
  storageProvider?: string | null;
  storageBucket?: string | null;
  storageCredentialsConfigured: boolean;
  redisConfigured: boolean;
  licenseEndpoint: string;
};

// Mirrors FSH.Modules.Private.Owner.Contracts.Dtos.BackupPlanDto.
export type BackupPlan = {
  dumpCommand: string;
  restoreCommand: string;
  integrityCheckCommand: string;
  verificationQueries: string[];
  notes: string[];
  clientToolsIncluded: boolean;
};

export function getDeploymentInfo(): Promise<DeploymentInfo> {
  return apiFetch<DeploymentInfo>("/api/v1/system/deployment");
}

export function getBackupPlan(): Promise<BackupPlan> {
  return apiFetch<BackupPlan>("/api/v1/system/backup-plan");
}
