import type { DeviceState, RunState, Step, StepState } from "./run.js";

export const runStateText: Record<RunState, string> = {
  WAITING: "Waiting for the devices",
  RUNNING: "Running",
  DONE: "Done",
  FAILED: "Failed",
  STOPPED: "Stopped",
};

export const stepStateText: Record<StepState, string> = {
  PLANNED: "Planned",
  RUNNING: "Running",
  DONE: "Done",
  FAILED: "Failed",
};

export const deviceStateText: Record<DeviceState, string> = {
  CONNECTING: "Connecting",
  READY: "Ready",
  BUSY: "Busy",
};

/** 83.4 seconds are "1:23". */
export function formatTime(seconds: number): string {
  const whole = Math.floor(seconds);
  return `${String(Math.floor(whole / 60))}:${String(whole % 60).padStart(2, "0")}`;
}

/** Gives the time between two times, for example "13.4 s". */
export function formatDuration(from: number, to: number): string {
  return `${(to - from).toFixed(1)} s`;
}

/** Says what a step does, for example "Move from waiting-1 to inspection-1". */
export function describeStep({ planned }: Step): string {
  return planned.from !== null && planned.to !== null
    ? `Move from ${planned.from} to ${planned.to}`
    : `Do program ${String(planned.program)}`;
}
