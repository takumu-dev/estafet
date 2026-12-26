import type { Run, Step } from "./run.js";

/** A run for the tests: the part is in the machine, and the third step did not start. */
export const exampleRun: Run = {
  name: "run-7",
  version: "0.1.0",
  factory: "standard",
  scenario: "one-part",
  state: "RUNNING",
  time: 30,
  startedAt: 2,
  endedAt: null,
  error: null,
  plans: [{ number: 1, reason: "First plan", madeAt: 2 }],
  steps: [
    exampleStep({ number: 1, device: "arm-2", from: "waiting-1", to: "inspection-1" }, 2, 19, {
      state: "DONE",
      startedAt: 2,
      endedAt: 15.5,
    }),
    exampleStep({ number: 2, device: "inspection-1", program: 1 }, 19, 39, {
      state: "RUNNING",
      startedAt: 16,
    }),
    exampleStep({ number: 3, device: "arm-2", from: "inspection-1", to: "waiting-1" }, 39, 56, {}),
  ],
  parts: [{ name: "B1", type: "B", place: "inspection-1" }],
  devices: [
    { name: "arm-2", vendor: "Ostrimek", model: "T6", state: "READY" },
    { name: "inspection-1", vendor: "Okulavo", model: "S2", state: "BUSY" },
  ],
};

function exampleStep(
  task: Pick<Step["planned"], "number" | "device"> & Partial<Step["planned"]>,
  start: number,
  end: number,
  actual: Partial<Step>,
): Step {
  return {
    state: "PLANNED",
    startedAt: null,
    endedAt: null,
    failure: null,
    ...actual,
    planned: { part: "B1", from: null, to: null, program: null, start, end, ...task },
  };
}
