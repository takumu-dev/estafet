import { RunClock } from "@estafet/common/clock";
import { beforeEach, expect, test } from "vitest";

import { dockNamed, exampleFleet, exampleObstacles, vehicleSize } from "./example.test-data.js";
import { Fleet, type FleetSettings } from "./fleet.js";
import { distance } from "./geometry.js";
import { MovingVehicles } from "./moving-vehicles.test-data.js";
import { type Dock, Roads } from "./roads.js";
import type { Transport } from "./transports.js";

const settings = exampleFleet();
/** With this speed, a vehicle needs the planned time of a trip, without the fixed part. */
const plannedSpeed = 1 / settings.planned.perMeter;

let clock: RunClock;
let vehicles: MovingVehicles;
let fleet: Fleet;
let events: Transport[];

function makeFleet(speed = plannedSpeed, ofFactory = settings): void {
  clock = new RunClock();
  clock.advanceTo(10);
  vehicles = new MovingVehicles(clock, ofFactory.vehicles, speed);
  events = [];
  fleet = new Fleet(clock, vehicles, ofFactory, (transport) => {
    events.push(transport);
  });
  vehicles.listener = fleet;
}

beforeEach(() => {
  makeFleet();
  vehicles.report("vehicle-1");
  vehicles.report("vehicle-2");
});

const toInspection = { order: 7, part: "B1", startArea: "machining", endArea: "inspection" };
const toMachining = { order: 8, part: "C1", startArea: "inspection", endArea: "machining" };

function stateOf(order: number): Transport {
  const result = fleet.find(order);
  if (result.kind !== "found") {
    throw new Error(result.message);
  }
  return result.transport;
}

/** Moves the time until a transport has a state. */
function advanceUntil(order: number, state: Transport["state"]): void {
  for (let step = 0; stateOf(order).state !== state; step += 1) {
    if (step > 2000) {
      throw new Error(`The transport stays in the state ${stateOf(order).state}.`);
    }
    vehicles.advance(0.1);
  }
}

/** The arm puts the part onto the vehicle of a transport, or takes it. */
function useTray(order: number, load: string | undefined): void {
  const transport = stateOf(order);
  const name = transport.state === "accepted" ? undefined : transport.vehicle;
  const vehicle = vehicles.vehicle(name ?? "");
  if (load === undefined) {
    delete vehicle.load;
  } else {
    vehicle.load = load;
  }
}

function eventsOf(order: number): string[] {
  return events.flatMap((transport) => (transport.order === order ? [transport.state] : []));
}

test("a transport takes a part from one area to the other", () => {
  expect(fleet.start(toInspection)).toMatchObject({
    kind: "started",
    transport: { state: "to_start", vehicle: "vehicle-1", dock: "machining-dock-1" },
  });
  advanceUntil(7, "at_start");
  useTray(7, "B1");
  expect(fleet.reportLoaded(7)).toMatchObject({ transport: { state: "loaded" } });
  advanceUntil(7, "at_end");
  expect(stateOf(7)).toMatchObject({ vehicle: "vehicle-1", dock: "inspection-dock-1" });
  useTray(7, undefined);
  expect(fleet.reportUnloaded(7)).toMatchObject({ transport: { state: "unloaded" } });
  advanceUntil(7, "completed");

  // The expected arrival can change, so a state can come more than one time.
  expect([...new Set(eventsOf(7))]).toEqual([
    "accepted",
    "to_start",
    "at_start",
    "loaded",
    "to_end",
    "at_end",
    "unloaded",
    "completed",
  ]);
  expect(stateOf(7)).toMatchObject({ acceptedAt: 10, changedAt: clock.now });
});

test("the vehicle does not leave the dock before the part is loaded", () => {
  fleet.start(toInspection);
  advanceUntil(7, "at_start");

  vehicles.advance(60);

  expect(stateOf(7).state).toBe("at_start");
  expect(vehicles.orders).toHaveLength(1);
});

test("the scheduler can end a transport before the vehicle gets the part", () => {
  fleet.start(toInspection);
  advanceUntil(7, "at_start");

  expect(fleet.reportUnloaded(7)).toMatchObject({ transport: { state: "unloaded" } });
  advanceUntil(7, "completed");

  expect(stateOf(7)).toMatchObject({ vehicle: "vehicle-1", dock: "machining-dock-1" });
  // The vehicle stays in its dock, and it is free for the next transport.
  fleet.start({ ...toInspection, order: 9, part: "A1" });
  expect(stateOf(9)).toMatchObject({ vehicle: "vehicle-1", dock: "machining-dock-1" });
});

test("a vehicle with a part cannot end its transport at the start", () => {
  fleet.start(toInspection);
  advanceUntil(7, "at_start");
  useTray(7, "B1");
  vehicles.report("vehicle-1", { load: "B1" });

  fleet.reportUnloaded(7);
  vehicles.advance(1);

  expect(stateOf(7)).toMatchObject({
    state: "failed",
    failure: "The part B1 is on the vehicle vehicle-1, which must be empty.",
  });
});

test("the vehicle that can be there first gets the transport", () => {
  fleet.start(toMachining);

  expect(stateOf(8)).toMatchObject({ vehicle: "vehicle-2", dock: "inspection-dock-2" });
});

test("a vehicle comes from the other area when the near one is busy", () => {
  fleet.start(toInspection);
  fleet.start({ ...toInspection, order: 9, part: "A1" });

  expect(stateOf(9)).toMatchObject({
    state: "to_start",
    vehicle: "vehicle-2",
    dock: "machining-dock-2",
  });
});

test("a transport waits when all vehicles are busy, and the oldest one is first", () => {
  fleet.start(toInspection);
  fleet.start(toMachining);
  fleet.start({ ...toInspection, order: 9, part: "A1" });
  fleet.start({ ...toMachining, order: 10, part: "A2" });
  expect([stateOf(9).state, stateOf(10).state]).toEqual(["accepted", "accepted"]);

  advanceUntil(7, "at_start");
  useTray(7, "B1");
  fleet.reportLoaded(7);
  advanceUntil(7, "at_end");
  useTray(7, undefined);
  fleet.reportUnloaded(7);
  advanceUntil(7, "completed");

  expect(stateOf(9)).toMatchObject({ vehicle: "vehicle-1" });
  expect(stateOf(10).state).toBe("accepted");
});

test("the expected arrival is the planned time of the path, and a slow vehicle corrects it", () => {
  makeFleet(plannedSpeed / 2);
  vehicles.report("vehicle-1");
  fleet.start(toInspection);
  advanceUntil(7, "at_start");
  useTray(7, "B1");
  fleet.reportLoaded(7);
  advanceUntil(7, "to_end");
  const departedAt = clock.now;
  const first = stateOf(7);
  const way = settings.roads.find(
    dockNamed(settings, "machining-dock-1"),
    dockNamed(settings, "inspection-dock-1"),
  );
  const { fixed, perMeter } = settings.planned;
  expect(first.state === "to_end" && first.expectedArrival).toBeCloseTo(
    departedAt + fixed + perMeter * (way?.length ?? 0),
  );
  events = [];

  advanceUntil(7, "at_end");

  const corrections = events.flatMap((transport) =>
    transport.state === "to_end" ? [transport.expectedArrival] : [],
  );
  expect(corrections.length).toBeGreaterThan(0);
  expect(Math.max(...corrections)).toBeGreaterThan(departedAt + 20);
});

test("the same order number does not start a second transport", () => {
  fleet.start(toInspection);

  expect(fleet.start(toInspection)).toMatchObject({ kind: "known", transport: { order: 7 } });
  expect(vehicles.orders).toHaveLength(1);
});

test("a second message about the same tray changes nothing", () => {
  fleet.start(toInspection);
  advanceUntil(7, "at_start");
  useTray(7, "B1");
  fleet.reportLoaded(7);
  advanceUntil(7, "to_end");

  expect(fleet.reportLoaded(7)).toMatchObject({ kind: "known", transport: { state: "to_end" } });
});

test.each([
  [{ ...toInspection, startArea: "moon" }, "unknown_area", "The area moon has no dock."],
  [
    { ...toInspection, endArea: "machining" },
    "same_area",
    "The start and the end are in the same area.",
  ],
])("a transport that is not possible is refused", (request, reason, message) => {
  expect(fleet.start(request)).toEqual({ kind: "refused", reason, message });
  expect(fleet.find(7)).toMatchObject({ kind: "refused", reason: "unknown_order" });
});

test("a message about the tray is refused when the vehicle does not wait for it", () => {
  fleet.start(toInspection);
  fleet.start({ ...toInspection, order: 9 });

  expect(fleet.reportLoaded(9)).toMatchObject({ kind: "refused", reason: "wrong_state" });
  expect(fleet.reportUnloaded(9)).toMatchObject({ kind: "refused", reason: "wrong_state" });
  expect(fleet.reportLoaded(5)).toMatchObject({
    kind: "refused",
    reason: "unknown_order",
    message: "The order 5 is unknown. The fleet manager possibly started again during the run.",
  });
});

test.each([
  [undefined, "The part B1 is not on the vehicle vehicle-1."],
  ["C1", "The part B1 is not on the vehicle vehicle-1."],
])("the transport fails when the vehicle has the part %s", (load, failure) => {
  fleet.start(toInspection);
  advanceUntil(7, "at_start");
  useTray(7, load);
  fleet.reportLoaded(7);

  advanceUntil(7, "failed");

  expect(stateOf(7)).toMatchObject({ failure, changedAt: clock.now });
});

test("a message about the tray of a failed transport gets the reason of the failure", () => {
  fleet.start(toInspection);
  advanceUntil(7, "at_start");
  vehicles.report("vehicle-1", { problem: "A wheel is lost." });

  expect(fleet.reportLoaded(7)).toMatchObject({
    kind: "known",
    transport: { state: "failed", failure: "A wheel is lost." },
  });
});

test("the transport fails when the part falls from the vehicle on the road", () => {
  fleet.start(toInspection);
  advanceUntil(7, "at_start");
  useTray(7, "B1");
  fleet.reportLoaded(7);
  advanceUntil(7, "to_end");
  useTray(7, undefined);

  advanceUntil(7, "failed");

  expect(eventsOf(7).at(-1)).toBe("failed");
});

test("the transport fails when its vehicle has a problem, and the other vehicle works", () => {
  fleet.start(toInspection);

  vehicles.report("vehicle-1", { problem: "A wheel is lost." });

  expect(stateOf(7)).toMatchObject({ state: "failed", failure: "A wheel is lost." });
  fleet.start({ ...toInspection, order: 9 });
  expect(stateOf(9)).toMatchObject({ vehicle: "vehicle-2" });
});

test("the transport fails when the program of its vehicle starts again", () => {
  fleet.start(toInspection);
  vehicles.advance(0.1);

  vehicles.report("vehicle-1", { order: "", isIdle: true });

  expect(stateOf(7)).toMatchObject({
    state: "failed",
    failure: "The vehicle vehicle-1 lost its order.",
  });
});

test("all transports fail when no vehicle can work", () => {
  fleet.start(toInspection);
  fleet.start(toMachining);
  fleet.start({ ...toInspection, order: 9 });

  fleet.onLost("vehicle-1", "The vehicle vehicle-1 lost its connection.");
  fleet.onLost("vehicle-2", "The vehicle vehicle-2 lost its connection.");

  expect(stateOf(9)).toMatchObject({
    state: "failed",
    failure:
      "No vehicle can work. The vehicle vehicle-1 lost its connection. The vehicle vehicle-2 lost its connection.",
  });
});

test("a transport fails when it starts after all vehicles are lost", () => {
  fleet.onLost("vehicle-1", "The vehicle vehicle-1 lost its connection.");
  fleet.onLost("vehicle-2", "The vehicle vehicle-2 lost its connection.");

  fleet.start(toInspection);

  expect(stateOf(7)).toMatchObject({
    state: "failed",
    failure:
      "No vehicle can work. The vehicle vehicle-1 lost its connection. The vehicle vehicle-2 lost its connection.",
  });
});

/** The factory of the example with one more area, to which each vehicle has a free way. */
function withStorage(): FleetSettings {
  const docks = [0, 1].map((index): Dock => {
    const [x, y] = [7 + index * 0.7, -2];
    const name = `storage-dock-${(index + 1).toString()}`;
    return {
      ...{ name, area: "storage", turn: -Math.PI / 2 },
      ...{ position: { x, y }, approach: { x, y: y + 0.7 } },
    };
  });
  const all = [...settings.docks, ...docks];
  return { ...settings, docks: all, roads: new Roads(exampleObstacles(), all, vehicleSize) };
}

test("a blocked transport does not stop a later one that is possible", () => {
  makeFleet(plannedSpeed, withStorage());
  vehicles.report("vehicle-1");
  vehicles.report("vehicle-2");
  fleet.start(toInspection);
  advanceUntil(7, "at_start");
  useTray(7, "B1");
  fleet.reportLoaded(7);
  vehicles.advance(1);
  fleet.start({ ...toInspection, order: 9, part: "A1" });
  fleet.start({ order: 10, part: "C1", startArea: "inspection", endArea: "storage" });

  fleet.onLost("vehicle-1", "A wheel is lost.");

  expect(stateOf(9).state).toBe("failed");
  advanceUntil(10, "at_start");
  useTray(10, "C1");
  fleet.reportLoaded(10);
  advanceUntil(10, "at_end");
});

/** Two transports in the same time. The first vehicle breaks after some seconds on its way. */
function breakOnRoad(second: typeof toInspection, seconds: number): Transport {
  makeFleet();
  vehicles.report("vehicle-1");
  vehicles.report("vehicle-2");
  fleet.start(toInspection);
  advanceUntil(7, "at_start");
  useTray(7, "B1");
  fleet.reportLoaded(7);
  advanceUntil(7, "to_end");
  fleet.start(second);
  for (let step = 0; step < seconds * 10; step += 1) {
    const { state } = stateOf(second.order);
    if (state === "at_start") {
      useTray(second.order, second.part);
      fleet.reportLoaded(second.order);
    }
    vehicles.advance(0.1);
  }
  fleet.onLost("vehicle-1", "A wheel is lost.");
  // Now nobody starts a new step.
  vehicles.advance(100);
  return stateOf(second.order);
}

test.each([toMachining, { ...toInspection, order: 9, part: "A1" }])(
  "no transport waits forever for the way of a vehicle that is lost on the road",
  (second) => {
    const ends = [1, 3, 5, 8, 12].map((seconds) => breakOnRoad(second, seconds));

    expect(ends.map(({ state }) => state)).not.toContain("accepted");
    expect(ends.map(({ state }) => state)).not.toContain("loaded");
    const failures = ends.flatMap((end) => (end.state === "failed" ? [end.failure] : []));
    expect(new Set(failures)).toEqual(
      new Set([
        expect.stringMatching(
          /^No vehicle can come to the area .* vehicle-1 cannot drive any more/,
        ),
      ]),
    );
  },
);

test("the failure names the vehicle that still has the part of a failed transport", () => {
  // The way of the first vehicle blocks the second one, which has its part.
  const failed = [1, 3, 5, 8, 12].find((seconds) => {
    const { state } = breakOnRoad(toMachining, seconds);
    return state === "failed" && eventsOf(8).includes("loaded");
  });
  expect(failed).toBeDefined();

  fleet.start({ ...toMachining, order: 9, part: "A1" });

  expect(stateOf(9)).toMatchObject({
    state: "failed",
    failure:
      "No vehicle can come to the area inspection. The vehicle vehicle-1 cannot drive any more. " +
      "The vehicle vehicle-2 still has the part C1.",
  });
});

test("the active transports end before the program stops", async () => {
  fleet.start(toInspection);
  advanceUntil(7, "at_start");
  useTray(7, "B1");
  fleet.reportLoaded(7);
  let isStopped = false;
  const stopping = fleet.stop(new Promise(() => undefined)).then(() => {
    isStopped = true;
  });
  expect(fleet.start(toMachining)).toMatchObject({ kind: "refused", reason: "unavailable" });
  advanceUntil(7, "at_end");
  await new Promise(setImmediate);
  expect(isStopped).toBe(false);

  useTray(7, undefined);
  fleet.reportUnloaded(7);
  advanceUntil(7, "completed");

  await stopping;
});

test("a transport that does not end is failed when the program stops", async () => {
  fleet.start(toInspection);

  await fleet.stop(Promise.resolve());

  expect(stateOf(7)).toMatchObject({ state: "failed", failure: "The fleet manager stopped." });
});

/** Random numbers from 0 to 1 that are the same in each test run. */
function randomNumbers(seed: number): () => number {
  let state = seed;
  return () => {
    state = (state * 48_271) % 2_147_483_647;
    return state / 2_147_483_647;
  };
}

// The test has its own limit for the steps. With other checks at the same time, it needs more than the
// standard 5 seconds.
test(
  "random transports all end, and the vehicles never touch each other",
  { timeout: 30_000 },
  () => {
    const smallest = Math.hypot(vehicleSize.length, vehicleSize.width);
    for (let seed = 1; seed <= 40; seed += 1) {
      const random = randomNumbers(seed * 7919);
      makeFleet(plannedSpeed * (0.5 + random()));
      vehicles.report("vehicle-1");
      vehicles.report("vehicle-2");
      const open = new Set<number>();
      const count = 8;
      let next = 1;
      for (let step = 0; next <= count || open.size > 0; step += 1) {
        if (step > 20_000) {
          const states = [...open].map((order) => stateOf(order).state).join(", ");
          throw new Error(`The transports of the seed ${seed.toString()} do not end: ${states}.`);
        }
        if (next <= count && random() < 0.02) {
          const request = random() < 0.5 ? toInspection : toMachining;
          fleet.start({ ...request, order: next, part: `P${next.toString()}` });
          open.add(next);
          next += 1;
        }
        for (const order of open) {
          const transport = stateOf(order);
          // The arm needs a random time.
          if (transport.state === "at_start" && random() < 0.02) {
            useTray(order, transport.part);
            fleet.reportLoaded(order);
          } else if (transport.state === "at_end" && random() < 0.02) {
            useTray(order, undefined);
            fleet.reportUnloaded(order);
          } else if (transport.state === "completed") {
            open.delete(order);
          } else {
            expect(transport.state).not.toBe("failed");
          }
        }
        vehicles.advance(0.1);
        const [one, other] = [...vehicles.vehicles.values()];
        if (one !== undefined && other !== undefined) {
          expect(distance(one.position, other.position)).toBeGreaterThan(smallest);
        }
      }
    }
  },
);

test("no trip starts before each vehicle sent its state", () => {
  makeFleet();
  vehicles.report("vehicle-2");

  fleet.start(toInspection);
  expect(stateOf(7).state).toBe("accepted");
  expect(vehicles.orders).toEqual([]);

  vehicles.report("vehicle-1");
  expect(stateOf(7)).toMatchObject({ state: "to_start", vehicle: "vehicle-1" });
});

test("a fleet manager that started again during a run moves no vehicle", () => {
  makeFleet();
  vehicles.report("vehicle-2");
  fleet.start(toInspection);

  // The vehicle still does the order of the fleet manager from before.
  vehicles.report("vehicle-1", { order: "7-start", lastPoint: 1, isIdle: false });
  fleet.start({ ...toInspection, order: 9 });

  const reason =
    "The fleet manager started again during the run, and it does not know its old transports.";
  expect(stateOf(7)).toMatchObject({ state: "failed", failure: `No vehicle can work. ${reason}` });
  expect(stateOf(9)).toMatchObject({ state: "failed", failure: `No vehicle can work. ${reason}` });
  expect(vehicles.orders).toEqual([]);
});

test("no vehicle moves when one of them never sent its state", () => {
  makeFleet();
  vehicles.report("vehicle-2");
  fleet.start(toInspection);

  fleet.onLost("vehicle-1", "The vehicle vehicle-1 is not connected.");

  // Nobody knows where the vehicle is, so another one could hit it.
  expect(stateOf(7)).toMatchObject({
    state: "failed",
    failure: "No vehicle can work. The vehicle vehicle-1 is not connected.",
  });
  expect(vehicles.orders).toEqual([]);
});

test("a failed transport has an expected arrival only when its vehicle is on the way", () => {
  fleet.start(toInspection);
  fleet.start({ ...toInspection, order: 9 });
  const { expectedArrival } = { expectedArrival: undefined, ...stateOf(9) };
  expect(expectedArrival).toBeGreaterThan(10);

  fleet.onLost("vehicle-2", "The vehicle vehicle-2 lost its connection.");
  // This vehicle is in its dock, but it has a part on its tray, which must be empty.
  vehicles.vehicle("vehicle-1").load = "X1";
  advanceUntil(7, "failed");

  expect(stateOf(9)).toMatchObject({ state: "failed", expectedArrival });
  expect(stateOf(7)).not.toHaveProperty("expectedArrival");
});
