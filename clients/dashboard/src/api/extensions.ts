import { apiFetch } from "@/lib/api-client";

export type ExtensionCapabilityDto = {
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

export type ExtensionDto = {
  id: string;
  name: string;
  version: string;
  description: string;
  enabled: boolean;
  builtIn: boolean;
  fingerprint: string;
  capabilities: ExtensionCapabilityDto[];
  updatedAtUtc: string | null;
};

export type SetExtensionEnabledInput = {
  enabled: boolean;
};

const BASE = "/api/v1/system/extensions";

export function getExtensions(): Promise<ExtensionDto[]> {
  return apiFetch<ExtensionDto[]>(BASE);
}

export function setExtensionEnabled(
  extensionId: string,
  input: SetExtensionEnabledInput,
): Promise<ExtensionDto> {
  return apiFetch<ExtensionDto>(`${BASE}/${encodeURIComponent(extensionId)}/enabled`, {
    method: "PUT",
    body: JSON.stringify(input),
  });
}
