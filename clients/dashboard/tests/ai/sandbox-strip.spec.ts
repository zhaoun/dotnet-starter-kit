import { expect, test } from "@playwright/test";
import { initialAgentRunState, type AgentRunState } from "../../src/api/agui";
import { sandboxStripState } from "../../src/pages/ai/sandbox-strip";

// The strip rule is pure, so these run without a browser. What they pin: a parked environment
// claims a wake-up only while the call that needs it is actually on the wire.

test.describe("sandbox strip", () => {
  test("a parked environment reports the wake-up while the file call is in flight", () => {
    const run: AgentRunState = {
      ...initialAgentRunState,
      status: "running",
      tools: [{ id: "call-1", name: "read_file", args: "{}" }],
    };

    expect(sandboxStripState("Suspended", run)).toBe("Resuming");
  });

  test("a chat-only turn on a parked environment must not claim a wake-up", () => {
    // Nothing is being restored, and the environment is not being paid for either — saying
    // "restoring" here would be a lie the reader cannot check.
    const run: AgentRunState = { ...initialAgentRunState, status: "running" };

    expect(sandboxStripState("Suspended", run)).toBe("Suspended");
  });

  test("once a call has returned the environment is awake whatever the last read said", () => {
    // The conversation is re-read only at the end of the turn, so the strip would otherwise fall
    // back to "suspended" between two calls and then claim a second wake-up that never happened.
    const run: AgentRunState = {
      ...initialAgentRunState,
      status: "running",
      tools: [{ id: "call-1", name: "read_file", args: "{}", result: "ok" }],
    };

    expect(sandboxStripState("Suspended", run)).toBe("Ready");
  });

  test("the other states are passed through untouched", () => {
    expect(sandboxStripState("Ready", initialAgentRunState)).toBe("Ready");
    expect(sandboxStripState("Cold", initialAgentRunState)).toBe("Cold");
    expect(sandboxStripState("Off", initialAgentRunState)).toBe("Off");
  });
});
