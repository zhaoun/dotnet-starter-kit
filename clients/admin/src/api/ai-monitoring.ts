import { apiFetch } from "@/lib/api-client";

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

const ROOT = "/api/v1/ai";

/** Operator monitoring (Ai.Monitor). The provider key never reaches the browser. */
export function getProviderBalance(providerId: string): Promise<AiProviderBalanceDto> {
  return apiFetch<AiProviderBalanceDto>(`${ROOT}/providers/${encodeURIComponent(providerId)}/balance`);
}

export function getPlatformUsage(): Promise<AiPlatformUsageDto> {
  return apiFetch<AiPlatformUsageDto>(`${ROOT}/usage/platform`);
}