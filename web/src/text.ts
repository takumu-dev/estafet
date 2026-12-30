import type { PossibleProblem, Problem } from "./problems.js";
import type { DeviceState, PartState, RunState, Step, StepState, Vehicle } from "./run.js";
import type { WaitResult } from "./waits.js";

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

export const partStateText: Record<PartState, string> = {
  SPARE: "Spare part",
  EXPECTED: "Arrives later",
  IN_PROCESS: "In process",
  COMPLETE: "Complete",
  REJECTED: "Rejected",
};

export const waitResultText: Record<WaitResult, string> = {
  GOOD: "Good",
  LATE: "Over the planned limit",
  TOO_LONG: "Over the maximum",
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
  // A device can end a step before it gets the newest time.
  return `${Math.max(0, to - from).toFixed(1)} s`;
}

/** Says what a step does, for example "Move from waiting-1 to inspection-1". */
export function describeStep({ planned, vehicle }: Step): string {
  switch (planned.task) {
    case "MOVE":
      return `Move from ${planned.from ?? "the vehicle"} to ${planned.to ?? "the vehicle"}`;
    case "PROCESS":
      return `Do program ${String(planned.program)}`;
    case "STORE":
      return `Store from ${String(planned.from)} in ${String(planned.to)}`;
    case "RETRIEVE":
      return `Retrieve from ${String(planned.from)} to ${String(planned.to)}`;
    case "BRING_VEHICLE":
      return `Bring ${vehicle ?? "a vehicle"} to ${String(planned.startArea)}`;
    case "DRIVE":
      return `Drive ${vehicle ?? "the vehicle"} to ${String(planned.endArea)}`;
    case "RELEASE_VEHICLE":
      return `Release ${vehicle ?? "the vehicle"}`;
  }
}

/** Says where a vehicle is and what it does, for example "At dock-1, free". */
export function describeVehicle(
  { place, part, expectedArrival }: Vehicle,
  hasFailedTrip: boolean,
): string {
  const task = part === null ? "free" : `for ${part}`;
  if (expectedArrival === null) {
    return `At ${place}, ${task}`;
  }
  return hasFailedTrip
    ? `On the way to ${place}, ${task}`
    : `To ${place}, ${task}, arrives at ${formatTime(expectedArrival)}`;
}

/** Says what a button for a problem does, for example "3 minutes slower". */
export function describePossibleProblem({ kind, seconds }: PossibleProblem): string {
  return kind === "slow"
    ? `${formatMinutes(seconds)} slower`
    : `stops for ${formatMinutes(seconds)}`;
}

/** Says what is wrong with a device, for example "cnc-1 is 3 minutes slower." */
export function describeProblem({ device, kind, seconds }: Problem): string {
  return kind === "slow"
    ? `${device} is ${formatMinutes(seconds)} slower.`
    : `${device} stops for ${formatMinutes(seconds)}.`;
}

/** Says when the additional time of a problem comes, or when it ends. */
export function describeProblemState({ kind, seconds, startedAt, state }: Problem): string {
  if (startedAt === null) {
    return kind === "slow"
      ? "It comes at the end of the active or the next program."
      : "It comes in the active or the next trip.";
  }
  const end = formatTime(startedAt + seconds);
  return state === "ended" ? `It ended at ${end}.` : `It ends at ${end}.`;
}

function formatMinutes(seconds: number): string {
  const minutes = seconds / 60;
  return minutes === 1 ? "1 minute" : `${String(minutes)} minutes`;
}
