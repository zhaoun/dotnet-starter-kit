import { apiFetch } from "@/lib/api-client";

// Mirrors FSH.Modules.Ai.Contracts.Dtos.AiSandboxMonitoringDto. Nullable quota values mean the
// deployment has not published limits yet; zero is a real limit and must not be treated as absent.
export type SandboxQuota = {
  maxConcurrentInstances: number | null;
  maxPausedInstances: number | null;
  inUse: number | null;
  pausedInUse: number | null;
};

export type SandboxMonitoringCounts = {
  total: number;
  running: number;
  paused: number;
  failed: number;
  vendorOnly: number;
  leaseOnly: number;
  unknown: number;
};

export type SandboxJobStatus = {
  name: string;
  state: string;
  lastStartedAtUtc: string | null;
  lastSucceededAtUtc: string | null;
  lastFailedAtUtc: string | null;
  lastError: string | null;
};

export type SandboxMonitoringSnapshot = {
  configured: boolean;
  backend: string | null;
  domain: string | null;
  apiUrl: string | null;
  template: string | null;
  controlPlaneState: string;
  inventorySupport: string;
  quota: SandboxQuota;
  counts: SandboxMonitoringCounts;
  jobs: SandboxJobStatus[];
  partialErrors: string[];
  observedAtUtc: string | null;
  stale: boolean;
};

export type SandboxInstance = {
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

export type SandboxInstancesResponse = {
  items: SandboxInstance[];
  pageNumber: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
  hasPrevious: boolean;
  hasNext: boolean;
};

export type SandboxInstancesParams = {
  pageNumber: number;
  pageSize: number;
  status?: string;
  tenantId?: string;
  // Values match the monitoring query's supported sort keys; query parameter names remain camelCase.
  sortBy: "CreatedAtUtc" | "Status" | "Tenant" | "ExpiresAtUtc";
  sortDir: "asc" | "desc";
};

export function getSandboxMonitoring(signal?: AbortSignal): Promise<SandboxMonitoringSnapshot> {
  return apiFetch<SandboxMonitoringSnapshot>("/api/v1/system/sandbox", { signal });
}

export function getSandboxInstances(
  params: SandboxInstancesParams,
  signal?: AbortSignal,
): Promise<SandboxInstancesResponse> {
  const query = new URLSearchParams({
    pageNumber: String(params.pageNumber),
    pageSize: String(params.pageSize),
    sortBy: params.sortBy,
    sortDir: params.sortDir,
  });
  if (params.status) query.set("status", params.status);
  if (params.tenantId) query.set("tenantId", params.tenantId);
  return apiFetch<SandboxInstancesResponse>(`/api/v1/system/sandbox/instances?${query}`, { signal });
}
