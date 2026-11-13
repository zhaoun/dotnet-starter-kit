import type { AgentRunState } from "@/api/agui";

/**
 * What the conversation's read-side reports about its sandbox. Declared here rather than imported
 * so this module — and the pure tests over it — stay clear of the app graph; the app's own build
 * keeps the two in agreement, since a wire state this does not name will not compile at the call.
 */
export type SandboxStatus = "Off" | "Ready" | "Cold" | "Suspended";

export type SandboxStripState = SandboxStatus | "Resuming";

/**
 * What the strip says while a turn is running.
 *
 * Resuming is not a wire value: a parked environment is woken by the file operation that needs it,
 * and that call is already on the wire while the wake-up runs. A chat-only turn never touches the
 * environment, so it must not claim a wake-up — and once a call has returned the environment is
 * awake, whatever the last read of the conversation said.
 */
export function sandboxStripState(status: SandboxStatus, run: AgentRunState): SandboxStripState {
  if (status !== "Suspended") {
    return status;
  }

  if (run.tools.some((tool) => tool.result !== undefined)) {
    return "Ready";
  }

  return run.status === "running" && run.tools.some((tool) => tool.result === undefined)
    ? "Resuming"
    : "Suspended";
}
