import { expect, test } from "@playwright/test";
import {
  agentRunReducer,
  initialAgentRunState,
  type AgentRunState,
  type AguiEvent,
} from "../../src/api/agui";

// The reducer is pure, so these run without a browser. They cover the two behaviours the AG-UI
// switch was supposed to fix or add: per-message accumulation, and surfacing a RUN_ERROR.

function apply(state: AgentRunState, ...events: AguiEvent[]): AgentRunState {
  return events.reduce((acc, event) => agentRunReducer(acc, { kind: "event", event }), state);
}

test.describe("agui reducer", () => {
  test("accumulates text per messageId instead of concatenating everything into one string", () => {
    // The old client kept a single streamText string, so interleaved messages merged into one
    // bubble. Two messages must stay separate even when their deltas interleave.
    const state = apply(
      initialAgentRunState,
      { type: "TEXT_MESSAGE_START", messageId: "m1" },
      { type: "TEXT_MESSAGE_CONTENT", messageId: "m1", delta: "Hello " },
      { type: "TEXT_MESSAGE_START", messageId: "m2" },
      { type: "TEXT_MESSAGE_CONTENT", messageId: "m2", delta: "World" },
      { type: "TEXT_MESSAGE_CONTENT", messageId: "m1", delta: "there" },
      { type: "TEXT_MESSAGE_END", messageId: "m1" },
      { type: "TEXT_MESSAGE_END", messageId: "m2" },
    );

    expect(state.texts).toEqual([
      { id: "m1", text: "Hello there" },
      { id: "m2", text: "World" },
    ]);
  });

  test("a RUN_ERROR surfaces its message and stops the run", () => {
    const state = apply(
      initialAgentRunState,
      { type: "RUN_STARTED", threadId: "t", runId: "r" },
      { type: "RUN_ERROR", message: "provider unavailable" },
    );

    expect(state.status).toBe("error");
    expect(state.error).toBe("provider unavailable");
  });

  test("a RUN_ERROR survives settling after the persisted turn is re-read", () => {
    const state = apply(
      initialAgentRunState,
      { type: "RUN_STARTED", threadId: "t", runId: "r" },
      { type: "RUN_ERROR", message: "provider unavailable" },
    );

    const settled = agentRunReducer(state, { kind: "settled" });
    expect(settled.status).toBe("error");
    expect(settled.error).toBe("provider unavailable");
    expect(settled.errorCode).toBeNull();
  });

  test("an empty successful finish becomes a persistent empty_response error", () => {
    const state = apply(
      initialAgentRunState,
      { type: "RUN_STARTED", threadId: "t", runId: "r" },
      { type: "TEXT_MESSAGE_CONTENT", messageId: "m1", delta: "   " },
      { type: "RUN_FINISHED", threadId: "t", runId: "r", outcome: { type: "success" } },
    );

    expect(state.status).toBe("error");
    expect(state.errorCode).toBe("empty_response");
    const settled = agentRunReducer(state, { kind: "settled" });
    expect(settled.status).toBe("error");
    expect(settled.errorCode).toBe("empty_response");
  });

  test("an interrupt outcome keeps the pending approvals and their tool arguments", () => {
    const state = apply(
      initialAgentRunState,
      { type: "TOOL_CALL_START", toolCallId: "call-1", toolCallName: "write_file" },
      { type: "TOOL_CALL_ARGS", toolCallId: "call-1", delta: '{"path":"a.txt"}' },
      {
        type: "RUN_FINISHED",
        threadId: "t",
        runId: "r",
        outcome: {
          type: "interrupt",
          interrupts: [
            { id: "ficc_call-1", reason: "tool_call", message: "Approval required", toolCallId: "call-1" },
          ],
        },
      },
    );

    expect(state.status).toBe("approval");
    expect(state.interrupts).toHaveLength(1);

    // Settling must not drop the tool calls: the resume payload reads its arguments from them.
    const settled = agentRunReducer(state, { kind: "settled" });
    expect(settled.status).toBe("approval");
    expect(settled.tools).toEqual([{ id: "call-1", name: "write_file", args: '{"path":"a.txt"}' }]);
    expect(settled.texts).toEqual([]);
  });

  test("a successful finish settles back to idle", () => {
    const state = apply(
      initialAgentRunState,
      { type: "TEXT_MESSAGE_CONTENT", messageId: "m1", delta: "answer" },
      { type: "RUN_FINISHED", threadId: "t", runId: "r", outcome: { type: "success" } },
    );

    expect(state.status).toBe("idle");
    expect(agentRunReducer(state, { kind: "settled" })).toEqual(initialAgentRunState);
  });

  test("unknown events are ignored without disturbing state", () => {
    const before = apply(initialAgentRunState, {
      type: "TEXT_MESSAGE_CONTENT",
      messageId: "m1",
      delta: "keep",
    });
    const after = agentRunReducer(before, {
      kind: "event",
      event: { type: "STATE_SNAPSHOT" } as unknown as AguiEvent,
    });

    expect(after).toEqual(before);
  });

  test("reasoning deltas accumulate and stay separate from the answer text", () => {
    // REASONING_* comes from the model, not a provider, so no server-side switch suppresses it.
    // It must be kept and shown, not swallowed: the reader is otherwise looking at a blank bubble
    // while the model thinks.
    const state = apply(
      initialAgentRunState,
      { type: "REASONING_START" },
      { type: "REASONING_MESSAGE_CONTENT", delta: "Let me " },
      { type: "REASONING_MESSAGE_CONTENT", delta: "think." },
      { type: "TEXT_MESSAGE_CONTENT", messageId: "m1", delta: "42" },
      { type: "REASONING_END" },
    );

    expect(state.reasoning).toEqual([{ id: "__run__", text: "Let me think." }]);
    expect(state.texts).toEqual([{ id: "m1", text: "42" }]);
  });

  test("settling a finished run drops the live reasoning with the text echo", () => {
    // Reasoning is never persisted for a plain answer, so keeping it after the transcript has been
    // re-read would show a block the next reload cannot reproduce.
    const running = apply(
      initialAgentRunState,
      { type: "REASONING_MESSAGE_CONTENT", delta: "hmm" },
      { type: "TEXT_MESSAGE_CONTENT", messageId: "m1", delta: "done" },
    );

    const settled = agentRunReducer(running, { kind: "settled" });

    expect(settled.reasoning).toEqual([]);
    expect(settled.texts).toEqual([]);
  });
});
