import { apiFetch } from "@/lib/api-client";

export type AiModelCatalogItemDto = {
  id: string;
  displayName: string;
  isConfigured: boolean;
};

export type AiTenantModelsDto = {
  allowedModels: string[];
  defaultModel: string | null;
  isInherited: boolean;
  catalog: AiModelCatalogItemDto[];
};

export type UpdateTenantAiModelsInput = {
  allowedModels: string[];
  defaultModel: string | null;
};

/** Read a tenant's model access + the platform catalog. Caller needs AiPermissions.ManageTenant. */
export async function getTenantAiModels(tenantId: string): Promise<AiTenantModelsDto> {
  return apiFetch<AiTenantModelsDto>(`/api/v1/ai/tenant-models`, {
    headers: { tenant: tenantId },
  });
}

/** Save a tenant's model access. Caller needs AiPermissions.ManageTenant. */
export async function updateTenantAiModels(
  tenantId: string,
  input: UpdateTenantAiModelsInput,
): Promise<AiTenantModelsDto> {
  return apiFetch<AiTenantModelsDto>(`/api/v1/ai/tenant-models`, {
    method: "PUT",
    headers: { tenant: tenantId },
    body: JSON.stringify(input),
  });
}