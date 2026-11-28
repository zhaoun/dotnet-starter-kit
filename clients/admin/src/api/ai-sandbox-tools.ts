import { apiFetch } from "@/lib/api-client";
import type { PagedResponse } from "@/lib/api-types";

export type AiSandboxPortDto = {
  name: string;
  port: number;
  protocol: string;
};

export type AiSandboxProbeDto = {
  path: string;
  port: number;
  scheme: string;
  readyTimeoutMs: number;
  probeTimeoutMs: number;
  probePeriodMs: number;
  successThreshold: number;
  failureThreshold: number;
};

export type AiSandboxToolDto = {
  toolId: string;
  toolName: string;
  toolType: string;
  status: string;
  statusReason: string | null;
  description: string | null;
  defaultTimeoutSeconds: number | null;
  networkMode: string | null;
  image: string | null;
  imageRegistryType: string | null;
  command: string | null;
  args: string[];
  environment: Record<string, string>;
  cpu: string | null;
  memory: string | null;
  storage: string | null;
  persistent: boolean;
  roleArn: string | null;
  ports: AiSandboxPortDto[];
  probe: AiSandboxProbeDto | null;
  tags: Record<string, string>;
  createdAtUtc: string | null;
  updatedAtUtc: string | null;
  isConfigured: boolean;
};

export type CreateAiSandboxToolInput = {
  toolName: string;
  toolType: string;
  description?: string | null;
  defaultTimeoutSeconds?: number | null;
  networkMode: string;
  image?: string | null;
  imageRegistryType?: string | null;
  command?: string | null;
  args?: string[];
  environment?: Record<string, string>;
  cpu?: string | null;
  memory?: string | null;
  storage?: string | null;
  persistent: boolean;
  roleArn?: string | null;
  ports?: AiSandboxPortDto[];
  probe?: AiSandboxProbeDto | null;
  tags?: Record<string, string>;
};

export type UpdateAiSandboxToolInput = {
  description?: string | null;
  networkMode?: string | null;
  image?: string | null;
  imageRegistryType?: string | null;
  command?: string | null;
  args?: string[];
  environment?: Record<string, string>;
  cpu?: string | null;
  memory?: string | null;
  storage?: string | null;
  ports?: AiSandboxPortDto[];
  probe?: AiSandboxProbeDto | null;
  tags?: Record<string, string>;
};

const BASE = "/api/v1/ai/operator/sandbox/tools";

export function getAiSandboxTools(params: {
  pageNumber?: number;
  pageSize?: number;
  search?: string;
  toolType?: string;
} = {}): Promise<PagedResponse<AiSandboxToolDto>> {
  const query = new URLSearchParams();
  query.set("PageNumber", String(params.pageNumber ?? 1));
  query.set("PageSize", String(params.pageSize ?? 20));
  if (params.search?.trim()) query.set("Search", params.search.trim());
  if (params.toolType?.trim()) query.set("ToolType", params.toolType.trim());
  return apiFetch<PagedResponse<AiSandboxToolDto>>(`${BASE}?${query}`);
}

export function createAiSandboxTool(input: CreateAiSandboxToolInput): Promise<AiSandboxToolDto> {
  return apiFetch<AiSandboxToolDto>(BASE, { method: "POST", body: JSON.stringify(input) });
}

export function updateAiSandboxTool(
  toolId: string,
  input: UpdateAiSandboxToolInput,
): Promise<AiSandboxToolDto> {
  return apiFetch<AiSandboxToolDto>(`${BASE}/${encodeURIComponent(toolId)}`, {
    method: "PUT",
    body: JSON.stringify(input),
  });
}

export function deleteAiSandboxTool(toolId: string): Promise<boolean> {
  return apiFetch<boolean>(`${BASE}/${encodeURIComponent(toolId)}`, { method: "DELETE" });
}
