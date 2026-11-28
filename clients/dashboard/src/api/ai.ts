import { env } from "@/env";
import i18n from "@/i18n";
import { tokenStore } from "@/auth/token-store";
import { apiFetch, ApiRequestError } from "@/lib/api-client";
// The shell already ships this parser (AppShell mounts SseProvider statically), so reusing it
// from a lazy route costs no extra bytes and keeps one SSE framing implementation in the app.
import { parseSseStream } from "@/sse/sse-context";
import type { AguiEvent, RunAgentInput } from "@/api/agui";

const BASE = "/api/v1/ai";

// ─── Enums (string-serialized via JsonStringEnumConverter) ───────────────

export type AiConversationStatus = "Active" | "Archived";
export type AiApprovalMode = "AskEveryTime" | "AutoApprove";

export type AiMessageRole = "User" | "Assistant" | "Tool" | "ApprovalRequest";

// ─── DTOs ─────────────────────────────────────────────────────────────────

export type AiConversationDto = {
  id: string;
  title: string;
  status: AiConversationStatus;
  createdByUserId: string;
  createdAtUtc: string;
  updatedAtUtc: string | null;
  messageCount: number;
  modelId: string | null;
  approvalMode: AiApprovalMode;
  /** Whether the deployment gives the agent file tools; false means no sandbox is configured. */
  fileToolsEnabled: boolean;
  /**
   * What file work costs right now: none is possible, one is attached, or one is built on demand.
   * A promise about latency and availability — the client never learns which vendor is behind it.
   */
  sandboxStatus: "Off" | "Ready" | "Cold" | "Suspended";
};

export type AiModelDto = {
  id: string;
  displayName: string;
  capabilities: string[];
  isDefault: boolean;
};

export type AiModelCatalogItemDto = {
  id: string;
  displayName: string;
  isConfigured: boolean;
};

export type AiUserModelsDto = {
  allowedModels: string[];
  isInherited: boolean;
  catalog: AiModelCatalogItemDto[];
};

export type AiMessageDto = {
  id: string;
  conversationId: string;
  role: AiMessageRole;
  content: string;
  inputTokens: number;
  outputTokens: number;
  createdAtUtc: string;
  toolName: string | null;
  toolCallId: string | null;
  /** Authoritative JSON for tool/approval rows; carries the interrupt id a reload resumes from. */
  payload: string | null;
};

export type PagedResponse<T> = {
  items: T[];
  pageNumber: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
  hasNext: boolean;
  hasPrevious: boolean;
};

export type AiUsageDto = {
  fromUtc: string;
  toUtc: string;
  totalInputTokens: number;
  totalOutputTokens: number;
  totalCachedReadTokens: number;
  byModel: {
    model: string;
    inputTokens: number;
    outputTokens: number;
    cachedReadTokens: number;
    callCount: number;
  }[];
};

// ─── Inputs ───────────────────────────────────────────────────────────────

export type SearchAiConversationsParams = {
  search?: string;
  status?: AiConversationStatus | null;
  pageNumber?: number;
  pageSize?: number;
  sortBy?: string;
  sortDir?: "asc" | "desc";
};

/** One PATCH covers rename, archive, unarchive and approval mode; an omitted field is left unchanged. */
export type UpdateAiConversationInput = {
  title?: string;
  status?: AiConversationStatus;
  approvalMode?: AiApprovalMode;
};

// ─── Endpoints ────────────────────────────────────────────────────────────

export function searchAiConversations(
  params: SearchAiConversationsParams = {},
): Promise<PagedResponse<AiConversationDto>> {
  const q = new URLSearchParams();
  if (params.search) q.set("Search", params.search);
  if (params.status) q.set("Status", params.status);
  q.set("PageNumber", String(params.pageNumber ?? 1));
  q.set("PageSize", String(params.pageSize ?? 20));
  if (params.sortBy) q.set("SortBy", params.sortBy);
  if (params.sortDir) q.set("SortDir", params.sortDir);
  return apiFetch<PagedResponse<AiConversationDto>>(`${BASE}/conversations?${q.toString()}`);
}

/** 201 Created with a bare JSON string carrying the new conversation's Guid. */
export function createAiConversation(
  title?: string,
  approvalMode: AiApprovalMode = "AskEveryTime",
): Promise<string> {
  return apiFetch<string>(`${BASE}/conversations`, {
    method: "POST",
    body: JSON.stringify({ title: title ?? null, approvalMode }),
  });
}

export function getAiConversation(id: string): Promise<AiConversationDto> {
  return apiFetch<AiConversationDto>(`${BASE}/conversations/${encodeURIComponent(id)}`);
}

export function updateAiConversation(
  id: string,
  input: UpdateAiConversationInput,
): Promise<AiConversationDto> {
  return apiFetch<AiConversationDto>(`${BASE}/conversations/${encodeURIComponent(id)}`, {
    method: "PATCH",
    body: JSON.stringify(input),
  });
}

export function setAiConversationApprovalMode(
  id: string,
  approvalMode: AiApprovalMode,
): Promise<AiConversationDto> {
  return apiFetch<AiConversationDto>(`${BASE}/conversations/${encodeURIComponent(id)}/approval-mode`, {
    method: "PUT",
    body: JSON.stringify({ approvalMode }),
  });
}

/** 204 No Content — apiFetch resolves to undefined. */
export function deleteAiConversation(id: string): Promise<void> {
  return apiFetch<void>(`${BASE}/conversations/${encodeURIComponent(id)}`, { method: "DELETE" });
}

/** Oldest first, so the newest turn is on the last page. */
export function listAiMessages(
  conversationId: string,
  params: { pageNumber?: number; pageSize?: number } = {},
): Promise<PagedResponse<AiMessageDto>> {
  const q = new URLSearchParams();
  q.set("PageNumber", String(params.pageNumber ?? 1));
  q.set("PageSize", String(params.pageSize ?? 50));
  return apiFetch<PagedResponse<AiMessageDto>>(
    `${BASE}/conversations/${encodeURIComponent(conversationId)}/messages?${q.toString()}`,
  );
}

export function getAiUsage(
  params: { fromUtc?: string; toUtc?: string } = {},
): Promise<AiUsageDto> {
  const q = new URLSearchParams();
  if (params.fromUtc) q.set("FromUtc", params.fromUtc);
  if (params.toUtc) q.set("ToUtc", params.toUtc);
  return apiFetch<AiUsageDto>(`${BASE}/usage?${q.toString()}`);
}

/** The models the current user may use, already filtered by tenant and user access. */
export function getAiModels(): Promise<AiModelDto[]> {
  return apiFetch<AiModelDto[]>(`${BASE}/models`);
}

/** A user's model access + the tenant's effective catalog. Needs Permissions.Ai.ManageUsers. */
export function getUserAiModels(userId: string): Promise<AiUserModelsDto> {
  return apiFetch<AiUserModelsDto>(`${BASE}/users/${encodeURIComponent(userId)}/models`);
}

/** Save a user's model access. Needs Permissions.Ai.ManageUsers. */
export function updateUserAiModels(
  userId: string,
  input: { allowedModels: string[] },
): Promise<AiUserModelsDto> {
  return apiFetch<AiUserModelsDto>(`${BASE}/users/${encodeURIComponent(userId)}/models`, {
    method: "PUT",
    body: JSON.stringify(input),
  });
}

// ─── Agent run (POST …/agent → AG-UI event stream) ────────────────────────

export type AgentRunHandlers = {
  onEvent: (event: AguiEvent) => void;
  signal: AbortSignal;
};

/**
 * Run the agent and consume its AG-UI events.
 *
 * Not EventSource (it cannot POST or carry auth headers) and not apiFetch (it buffers the
 * body and owns the refresh-and-retry path). A run is one-shot: replaying it after a 401
 * would re-send the prompt and re-spend tokens, so a refusal is surfaced, never retried.
 * Aborting through `signal` closes the fetch; the backend keeps the partial answer and the
 * spend it already produced, so the caller re-reads the conversation afterwards.
 *
 * The same endpoint carries an approval answer: pass an input whose `resume` entries answer
 * the interrupts that ended the previous run.
 */
export async function runAiAgent(
  input: RunAgentInput,
  { onEvent, signal }: AgentRunHandlers,
): Promise<void> {
  const accessToken = tokenStore.getAccessToken();
  const tenant = tokenStore.getTenant() ?? env.defaultTenant;

  const response = await fetch(`${env.apiBase}${BASE}/agent`, {
    method: "POST",
    headers: {
      "Content-Type": "application/json",
      // Load-bearing: AuditHttpMiddleware buffers the entire response body unless Accept
      // names text/event-stream, and a buffered stream hangs the UI until the run ends.
      Accept: "text/event-stream",
      "Accept-Language": i18n.resolvedLanguage || "en-US",
      ...(accessToken ? { Authorization: `Bearer ${accessToken}` } : {}),
      ...(tenant ? { tenant } : {}),
    },
    body: JSON.stringify(input),
    signal,
  });

  if (!response.ok || !response.body) {
    const problem = (await response.json().catch(() => null)) as
      | { title?: string; detail?: string }
      | null;
    throw new ApiRequestError(
      response.status,
      problem?.detail ?? problem?.title ?? response.statusText,
    );
  }

  const reader = response.body.getReader();
  for await (const frame of parseSseStream(reader)) {
    // AG-UI frames are bare data lines; the discriminator lives inside the JSON.
    onEvent(JSON.parse(frame.data) as AguiEvent);
  }
}

// ─── Sandbox status (deployment-level, not per conversation) ─────────────

export type AiSandboxSupport = "Supported" | "Absent" | "Unknown";

export type AiSandboxCapability = { name: string; support: AiSandboxSupport };

export type AiSandboxStatusDto = {
  configured: boolean;
  backend: string | null;
  domain: string | null;
  apiUrl: string | null;
  template: string | null;
  capabilities: {
    items: AiSandboxCapability[];
    maxConcurrentInstances: number | null;
    maxTimeoutSeconds: number | null;
  };
};

export type AiSandboxProbeResultDto = {
  status: "Unreachable" | "Rejected" | "TemplateUnusable" | "Ready";
  diagnostics: string[];
  gaps: { capability: string; declared: AiSandboxSupport; observed: AiSandboxSupport }[];
};

export function getAiSandboxStatus(): Promise<AiSandboxStatusDto> {
  return apiFetch<AiSandboxStatusDto>(`${BASE}/sandbox`);
}

/** Billable: the server creates and releases one sandbox to test the connection. */
export function probeAiSandbox(signal?: AbortSignal): Promise<AiSandboxProbeResultDto> {
  return apiFetch<AiSandboxProbeResultDto>(`${BASE}/sandbox/probe`, { method: "POST", signal });
}
