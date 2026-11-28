// AG-UI wire contract. Every literal here was captured from the live host by
// AguiHostingProbeTests / AgentEndpointWiringProbeTests, not taken from protocol memory.
//
// Frames are bare `data: {json}` lines with no `event:` name, so the discriminator is the JSON
// `type` field and the shared parseSseStream needs no changes.

export type AguiInterrupt = {
  id: string;
  reason: string;
  message: string;
  toolCallId: string;
};

export type AguiOutcome =
  | { type: "success" }
  | { type: "interrupt"; interrupts: AguiInterrupt[] };

export type AguiEvent =
  | { type: "RUN_STARTED"; threadId: string; runId: string }
  | { type: "TEXT_MESSAGE_START"; messageId: string; role?: string }
  | { type: "TEXT_MESSAGE_CONTENT"; messageId: string; delta: string }
  | { type: "TEXT_MESSAGE_END"; messageId: string }
  | { type: "TOOL_CALL_START"; toolCallId: string; toolCallName: string }
  | { type: "TOOL_CALL_ARGS"; toolCallId: string; delta: string }
  | { type: "TOOL_CALL_END"; toolCallId: string }
  | { type: "TOOL_CALL_RESULT"; messageId: string; toolCallId: string; content: string }
  | { type: "REASONING_START" }
  | { type: "REASONING_MESSAGE_CONTENT"; messageId?: string; delta: string }
  | { type: "REASONING_END" }
  | { type: "RUN_FINISHED"; threadId: string; runId: string; outcome?: AguiOutcome }
  | { type: "RUN_ERROR"; message?: string; code?: string };

/**
 * An answer to an interrupt, sent on the run that continues from it. The host needs both the
 * interrupt id (which the function-invoking client prefixes with "ficc_") and the tool call it
 * concerns; a payload carrying only `approved` is silently treated as no answer at all.
 */
export type AguiResume = {
  interruptId: string;
  status: "resolved" | "cancelled";
  toolCallId: string;
  payload: {
    approved: boolean;
    toolCall: { callId: string; name: string; arguments: Record<string, unknown> };
  };
};

export type RunAgentInput = {
  threadId: string;
  runId: string;
  state: Record<string, unknown>;
  tools: unknown[];
  context: unknown[];
  messages: { id: string; role: string; content: string }[];
  resume?: AguiResume[];
  /** Catalog model id the caller picked; the server re-pins the conversation to it. */
  modelId?: string | null;
};

export function newRunInput(
  threadId: string,
  content: string,
  modelId?: string | null,
): RunAgentInput {
  return {
    threadId,
    runId: `run-${Date.now()}`,
    state: {},
    tools: [],
    context: [],
    messages: [{ id: `m-${Date.now()}`, role: "user", content }],
    modelId: modelId ?? null,
  };
}

export function approvalResume(
  interrupt: AguiInterrupt,
  toolName: string,
  args: Record<string, unknown>,
  approved: boolean,
): AguiResume {
  return {
    interruptId: interrupt.id,
    status: approved ? "resolved" : "cancelled",
    toolCallId: interrupt.toolCallId,
    payload: {
      approved,
      toolCall: { callId: interrupt.toolCallId, name: toolName, arguments: args },
    },
  };
}

export type AgentToolCall = {
  id: string;
  name: string;
  args: string;
  result?: string;
};

export type AgentRunState = {
  status: "idle" | "running" | "approval" | "error";
  /** Assistant text keyed by messageId, so interleaved messages never concatenate into one. */
  texts: { id: string; text: string }[];
  /**
   * Model reasoning, accumulated as it arrives. Reasoning is not persisted for a plain answer —
   * only tool calls keep it — so this is live-only and a reload will not bring it back.
   */
  reasoning: { id: string; text: string }[];
  tools: AgentToolCall[];
  interrupts: AguiInterrupt[];
  error: string | null;
  errorCode: "empty_response" | null;
};

export const initialAgentRunState: AgentRunState = {
  status: "idle",
  texts: [],
  reasoning: [],
  tools: [],
  interrupts: [],
  error: null,
  errorCode: null,
};

export type AgentRunAction =
  | { kind: "start" }
  | { kind: "event"; event: AguiEvent }
  | { kind: "fail"; message: string }
  /** The persisted turn has been re-read: drop the live echo but keep a pending approval. */
  | { kind: "settled" }
  | { kind: "reset" };

export function agentRunReducer(state: AgentRunState, action: AgentRunAction): AgentRunState {
  switch (action.kind) {
    case "start":
      return { ...initialAgentRunState, status: "running" };
    case "reset":
      return initialAgentRunState;
    case "settled":
      // Keep the tool calls: the approval card reads its arguments from them, and those arguments
      // are what the resume payload sends back. Only the text echo is dropped — the transcript has it.
      return state.status === "approval" || state.status === "error"
        ? { ...state, texts: [], reasoning: [] }
        : initialAgentRunState;
    case "fail":
      return { ...state, status: "error", error: action.message, errorCode: null };
    case "event":
      return applyEvent(state, action.event);
    default:
      return state;
  }
}

function applyEvent(state: AgentRunState, event: AguiEvent): AgentRunState {
  switch (event.type) {
    case "RUN_STARTED":
      return { ...state, status: "running" };

    case "TEXT_MESSAGE_CONTENT": {
      const existing = state.texts.find((t) => t.id === event.messageId);
      return {
        ...state,
        texts: existing
          ? state.texts.map((t) =>
              t.id === event.messageId ? { ...t, text: t.text + event.delta } : t,
            )
          : [...state.texts, { id: event.messageId, text: event.delta }],
      };
    }

    case "REASONING_MESSAGE_CONTENT": {
      const id = event.messageId ?? "__run__";
      const existing = state.reasoning.find((r) => r.id === id);
      return {
        ...state,
        reasoning: existing
          ? state.reasoning.map((r) =>
              r.id === id ? { ...r, text: r.text + event.delta } : r,
            )
          : [...state.reasoning, { id, text: event.delta }],
      };
    }

    case "TOOL_CALL_START":
      return {
        ...state,
        tools: [...state.tools, { id: event.toolCallId, name: event.toolCallName, args: "" }],
      };

    case "TOOL_CALL_ARGS":
      return {
        ...state,
        tools: state.tools.map((t) =>
          t.id === event.toolCallId ? { ...t, args: t.args + event.delta } : t,
        ),
      };

    case "TOOL_CALL_RESULT":
      return {
        ...state,
        tools: state.tools.map((t) =>
          t.id === event.toolCallId ? { ...t, result: event.content } : t,
        ),
      };

    case "RUN_FINISHED":
      if (event.outcome?.type === "interrupt") {
        return { ...state, status: "approval", interrupts: event.outcome.interrupts };
      }
      return state.texts.some((entry) => entry.text.trim().length > 0)
        ? { ...state, status: "idle", error: null, errorCode: null }
        : { ...state, status: "error", error: null, errorCode: "empty_response" };

    case "RUN_ERROR":
      return {
        ...state,
        status: "error",
        error: event.message ?? event.code ?? "Agent run failed",
        errorCode: null,
      };

    // TEXT_MESSAGE_START/END, TOOL_CALL_END and anything the host adds later carry no state we
    // need. State/activity providers are disabled server-side, but REASONING_* still arrives: it
    // comes from the model, not a provider, so no Disable* flag suppresses it. The deltas above are
    // kept and rendered; the bracketing START/END events only delimit them.
    default:
      console.debug("[agui] ignoring event", event.type);
      return state;
  }
}