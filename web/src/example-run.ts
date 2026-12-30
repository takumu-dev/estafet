import type { Part, Run, Step } from "./run.js";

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
  missedPlans: [],
  timeLimits: [],
  steps: [
    exampleStep({ number: 1, device: "arm-2", from: "waiting-1", to: "inspection-1" }, 2, 19, {
      state: "DONE",
      startedAt: 2,
      endedAt: 15.5,
    }),
    exampleStep({ number: 2, device: "inspection-1", task: "PROCESS", program: 1 }, 19, 39, {
      state: "RUNNING",
      startedAt: 16,
    }),
    exampleStep({ number: 3, device: "arm-2", from: "inspection-1", to: "waiting-1" }, 39, 56, {}),
  ],
  parts: [examplePart({ place: "inspection-1" })],
  devices: [
    { name: "arm-2", machineType: null, vendor: "Ostrimek", model: "T6", state: "READY" },
    {
      name: "inspection-1",
      machineType: "inspection",
      vendor: "Okulavo",
      model: "S2",
      state: "BUSY",
    },
  ],
  vehicles: [],
};

/** A vehicle drives with the part to the other area, and it is later than the plan. */
export const exampleRunWithVehicles: Run = {
  ...exampleRun,
  time: 50,
  steps: [
    exampleTransport({ number: 1, task: "BRING_VEHICLE" }, 2, 2, {
      state: "DONE",
      startedAt: 2,
      endedAt: 3,
      vehicle: "vehicle-1",
    }),
    exampleStep({ number: 2, device: "arm-1", from: "cnc-1" }, 2, 19, {
      state: "DONE",
      startedAt: 3,
      endedAt: 20,
    }),
    exampleTransport({ number: 3, task: "DRIVE" }, 19, 40, {
      state: "RUNNING",
      startedAt: 20,
      expectedEnd: 52.5,
      vehicle: "vehicle-1",
    }),
    exampleStep({ number: 4, device: "arm-2", to: "inspection-1" }, 40, 57, {}),
    exampleTransport({ number: 5, task: "RELEASE_VEHICLE" }, 57, 57, {}),
  ],
  parts: [examplePart({ place: "vehicle-1" })],
  devices: [
    { name: "arm-2", machineType: null, vendor: "Ostrimek", model: "T6", state: "READY" },
    { name: "arm-1", machineType: null, vendor: "Brontavel", model: "B6", state: "READY" },
    { name: "fleet-1", machineType: null, vendor: "Trolvanti", model: "Fleet", state: "BUSY" },
  ],
  vehicles: [
    {
      name: "vehicle-1",
      vendor: "Trolvanti",
      model: "V1",
      state: "BUSY",
      place: "inspection-dock-1",
      part: "B1",
      expectedArrival: 52.5,
    },
    {
      name: "vehicle-2",
      vendor: "Trolvanti",
      model: "V1",
      state: "READY",
      place: "inspection-dock-2",
      part: null,
      expectedArrival: null,
    },
  ],
};

/** The part goes from its cell through the machine and back into the rack. */
export const exampleRunWithStorage: Run = {
  ...exampleRun,
  steps: [
    exampleStep(
      {
        number: 1,
        device: "storage-robot-1",
        task: "RETRIEVE",
        from: "storage-1-2",
        to: "storage-out",
      },
      2,
      11,
      { state: "DONE", startedAt: 2, endedAt: 10 },
    ),
    exampleStep(
      {
        number: 2,
        device: "storage-robot-1",
        task: "STORE",
        from: "storage-in",
        to: "storage-2-3",
      },
      65,
      74,
      {},
    ),
  ],
  devices: [
    {
      name: "storage-robot-1",
      machineType: null,
      vendor: "Stavrack",
      model: "H20",
      state: "READY",
    },
    ...exampleRun.devices,
  ],
};

/** One spare part is left, and one part is rejected. */
export const exampleRunWithSpareParts: Run = {
  ...exampleRun,
  parts: [
    examplePart({ place: "inspection-1" }),
    examplePart({ name: "B2", state: "SPARE", place: "waiting-2" }),
    examplePart({
      name: "A1",
      type: "A",
      state: "REJECTED",
      rejection: { time: 25, reason: "It waited too long between cnc and wash." },
      place: "reject-1",
    }),
  ],
};

/** Three parts go from the CNC to the wash. The first one is there, the second one waits, and the third one
 * is not cut yet. */
export const exampleRunWithTimeLimit: Run = {
  ...exampleRun,
  time: 700,
  timeLimits: [{ after: "cnc", before: "wash", planned: 480, maximum: 600 }],
  steps: [
    exampleStep({ number: 1, device: "cnc-1", task: "PROCESS", program: 1 }, 0, 100, {
      state: "DONE",
      startedAt: 0,
      endedAt: 100,
    }),
    exampleStep({ number: 2, device: "arm-1", from: "cnc-1", to: "wash-1" }, 100, 117, {
      state: "DONE",
      startedAt: 100,
      endedAt: 117,
    }),
    exampleStep({ number: 3, device: "wash-1", task: "PROCESS", program: 1 }, 160, 400, {
      state: "RUNNING",
      startedAt: 170,
    }),
    exampleStep({ number: 4, part: "B2", device: "cnc-1", task: "PROCESS", program: 1 }, 100, 200, {
      state: "DONE",
      startedAt: 100,
      endedAt: 210,
    }),
    exampleStep(
      { number: 5, part: "B2", device: "wash-1", task: "PROCESS", program: 1 },
      660,
      900,
      {},
    ),
    exampleStep(
      { number: 6, part: "B3", device: "cnc-1", task: "PROCESS", program: 1 },
      700,
      800,
      {},
    ),
    exampleStep(
      { number: 7, part: "B3", device: "wash-1", task: "PROCESS", program: 1 },
      1000,
      1240,
      {},
    ),
  ],
  parts: [
    examplePart({ place: "wash-1" }),
    examplePart({ name: "B2", place: "rack-1" }),
    examplePart({ name: "B3", place: "rack-2" }),
  ],
  devices: [
    { name: "cnc-1", machineType: "cnc", vendor: "Kestrun", model: "M5", state: "READY" },
    { name: "wash-1", machineType: "wash", vendor: "Laverro", model: "W1", state: "BUSY" },
  ],
};

function examplePart(part: Partial<Part>): Part {
  return {
    name: "B1",
    type: "B",
    state: "IN_PROCESS",
    rejection: null,
    place: "waiting-1",
    ...part,
  };
}

function exampleTransport(
  task: Pick<Step["planned"], "number" | "task">,
  start: number,
  end: number,
  actual: Partial<Step>,
): Step {
  const areas = { startArea: "machining", endArea: "inspection" };
  return exampleStep({ device: "fleet-1", ...areas, ...task }, start, end, actual);
}

function exampleStep(
  task: Pick<Step["planned"], "number" | "device"> & Partial<Step["planned"]>,
  start: number,
  end: number,
  actual: Partial<Step>,
): Step {
  return {
    plan: 1,
    state: "PLANNED",
    startedAt: null,
    endedAt: null,
    expectedEnd: null,
    vehicle: null,
    failure: null,
    ...actual,
    planned: {
      part: "B1",
      task: "MOVE",
      from: null,
      to: null,
      program: null,
      startArea: null,
      endArea: null,
      start,
      end,
      ...task,
    },
  };
}
