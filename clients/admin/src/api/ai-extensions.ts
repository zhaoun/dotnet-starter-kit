import { apiFetch } from "@/lib/api-client";

export type AiExtensionCapabilityDto = {
  id: string;
  kind: string;
  triggers: string[];
  inputs: string[];
  outputs: string[];
  environment: string[];
  permissions: string[];
  tools: string[];
  skill: string;
  scripts: string[];
  steps: string[];
  validation: string[];
  recovery: string;
  autonomy: string;
};

export type AiExtensionDto = {
  id: string;
  name: string;
  version: string;
  description: string;
  enabled: boolean;
  builtIn: boolean;
  fingerprint: string;
  capabilities: AiExtensionCapabilityDto[];
  updatedAtUtc: string | null;
};

export type SetAiExtensionEnabledInput = {
  enabled: boolean;
};

const BASE = "/api/v1/ai/operator/extensions";

export function getAiExtensions(): Promise<AiExtensionDto[]> {
  return apiFetch<AiExtensionDto[]>(BASE);
}

export function setAiExtensionEnabled(
  extensionId: string,
  input: SetAiExtensionEnabledInput,
): Promise<AiExtensionDto> {
  return apiFetch<AiExtensionDto>(`${BASE}/${encodeURIComponent(extensionId)}/enabled`, {
    method: "PUT",
    body: JSON.stringify(input),
  });
}
