import { apiFetch } from "@/lib/api-client";

export type AiOperatorSettingsDto = {
  maxIterations: number;
  configuredDefault: number;
  isDatabaseOverride: boolean;
  minimumIterations: number;
  maximumIterations: number;
  updatedAtUtc: string | null;
};

const ROOT = "/api/v1/ai/operator/settings";

export function getAiOperatorSettings(): Promise<AiOperatorSettingsDto> {
  return apiFetch<AiOperatorSettingsDto>(ROOT);
}

export function updateAiOperatorSettings(maxIterations: number | null): Promise<AiOperatorSettingsDto> {
  return apiFetch<AiOperatorSettingsDto>(ROOT, {
    method: "PUT",
    body: JSON.stringify({ maxIterations }),
  });
}
