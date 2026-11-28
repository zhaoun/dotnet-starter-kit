import { apiFetch } from "@/lib/api-client";
import type { PagedResponse } from "@/lib/api-types";

export type AiProviderBalanceDto = {
  providerId: string;
  isAvailable: boolean;
  currency: string;
  totalBalance: string;
  grantedBalance: string;
  toppedUpBalance: string;
  retrievedAtUtc: string;
};

export type AiUsageByModelDto = {
  model: string;
  inputTokens: number;
  outputTokens: number;
  cachedReadTokens: number;
  callCount: number;
};

export type AiUsageByDayDto = {
  date: string;
  inputTokens: number;
  outputTokens: number;
  cachedReadTokens: number;
  callCount: number;
};

export type AiPlatformUsageDto = {
  fromUtc: string;
  toUtc: string;
  totalInputTokens: number;
  totalOutputTokens: number;
  totalCachedReadTokens: number;
  byModel: AiUsageByModelDto[];
  byDay: AiUsageByDayDto[];
};

export type AiSandboxQuotaDto = {
  maxConcurrentInstances: number | null;
  maxPausedInstances: number | null;
  inUse: number | null;
  pausedInUse: number | null;
};

export type AiSandboxMonitoringCountsDto = {
  total: number;
  running: number;
  paused: number;
  failed: number;
  vendorOnly: number;
  leaseOnly: number;
  unknown: number;
};

export type AiSandboxJobStatusDto = {
  name: string;
  state: string;
  lastStartedAtUtc: string | null;
  lastSucceededAtUtc: string | null;
  lastFailedAtUtc: string | null;
  lastError: string | null;
};

export type AiSandboxMonitoringDto = {
  configured: boolean;
  backend: string | null;
  domain: string | null;
  apiUrl: string | null;
  template: string | null;
  controlPlaneState: string;
  inventorySupport: string;
  quota: AiSandboxQuotaDto;
  counts: AiSandboxMonitoringCountsDto;
  jobs: AiSandboxJobStatusDto[];
  partialErrors: string[];
  observedAtUtc: string | null;
  stale: boolean;
};

export type AiSandboxInstanceDto = {
  instanceId: string;
  tenantId: string | null;
  conversationId: string | null;
  leaseId: string | null;
  backend: string;
  template: string | null;
  providerStatus: string;
  leaseStatus: string;
  reconciliationStatus: string;
  createdAtUtc: string | null;
  expiresAtUtc: string | null;
  lastActivityAtUtc: string | null;
  invocationCount: number;
  succeededCount: number;
  failedCount: number;
  p95DurationMs: number;
  artifactBytes: number;
};

export type ListAiSandboxInstancesParams = {
  pageNumber?: number;
  pageSize?: number;
  status?: string;
  tenantId?: string;
  sortBy?: string;
  sortDir?: "asc" | "desc";
};

const ROOT = "/api/v1/ai";

/** Read-only operator monitoring (Ai.MonitorSandboxes). Does not probe the control plane. */
export function getAiSandboxMonitoring(): Promise<AiSandboxMonitoringDto> {
  return apiFetch<AiSandboxMonitoringDto>(`${ROOT}/operator/sandbox`);
}

export function listAiSandboxInstances(
  params: ListAiSandboxInstancesParams = {},
): Promise<PagedResponse<AiSandboxInstanceDto>> {
  const query = new URLSearchParams({
    PageNumber: String(params.pageNumber ?? 1),
    PageSize: String(params.pageSize ?? 20),
    SortBy: params.sortBy ?? "CreatedAtUtc",
    SortDir: params.sortDir ?? "desc",
  });
  if (params.status?.trim()) query.set("Status", params.status.trim());
  if (params.tenantId?.trim()) query.set("TenantId", params.tenantId.trim());
  return apiFetch<PagedResponse<AiSandboxInstanceDto>>(`${ROOT}/operator/sandbox/instances?${query}`);
}

/** Operator monitoring (Ai.MonitorPlatform). The provider key never reaches the browser. */
export function getProviderBalance(providerId: string): Promise<AiProviderBalanceDto> {
  return apiFetch<AiProviderBalanceDto>(`${ROOT}/providers/${encodeURIComponent(providerId)}/balance`);
}

export function getPlatformUsage(): Promise<AiPlatformUsageDto> {
  return apiFetch<AiPlatformUsageDto>(`${ROOT}/usage/platform`);
}