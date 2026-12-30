import type { ReactElement } from "react";
import type { DeviceState, PartState, RunState, StepState } from "../run.js";
import type { WaitResult } from "../waits.js";

type State = RunState | StepState | DeviceState | PartState | WaitResult;

const icons: Record<State, string> = {
  CONNECTING: "○",
  WAITING: "○",
  PLANNED: "○",
  SPARE: "○",
  EXPECTED: "○",
  STOPPED: "■",
  READY: "✓",
  DONE: "✓",
  COMPLETE: "✓",
  GOOD: "✓",
  RUNNING: "▶",
  BUSY: "▶",
  IN_PROCESS: "▶",
  LATE: "!",
  TOO_LONG: "✕",
  REJECTED: "✕",
  FAILED: "✕",
};

/** A state as an icon and a text, so the color is never the only sign. */
export function StateMark({ state, text }: { state: State; text: string }): ReactElement {
  return (
    <span className={`state state-${state.toLowerCase()}`}>
      <span className="state-icon" aria-hidden="true">
        {icons[state]}
      </span>
      {text}
    </span>
  );
}
