import type { ReactElement } from "react";
import type { DeviceState, RunState, StepState } from "../run.js";

type State = RunState | StepState | DeviceState;

const icons: Record<State, string> = {
  CONNECTING: "○",
  WAITING: "○",
  PLANNED: "○",
  STOPPED: "■",
  READY: "✓",
  DONE: "✓",
  RUNNING: "▶",
  BUSY: "▶",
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
