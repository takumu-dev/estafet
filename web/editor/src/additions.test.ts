import { describe, expect, it } from "vitest";
import { add, type Added, type Addition, type Surroundings } from "./additions.js";
import { removeObject } from "./changes.js";
import {
  exampleArm,
  exampleFactory,
  exampleManager,
  exampleRobot,
  exampleVehicle,
  exampleWash,
} from "./example-factory.js";
import type { Factory } from "./factory.js";
import { floorObjects, objectAt } from "./objects.js";

const around: Surroundings = {
  placeNames: new Set(),
  plannedTimes: { arm_move: 1, storage_move: 10, vehicle_trip: { fixed: 5, per_meter: 2.6 } },
};

function addTo(factory: Factory, addition: Addition, more: Partial<Surroundings> = {}): Added {
  const added = add(factory, addition, { ...around, ...more });
  if (!added) {
    throw new Error("The factory cannot have the object.");
  }
  return added;
}

function never(): never {
  throw new Error("The example must have it.");
}

function without(factory: Factory, path: string): Factory {
  const object = objectAt(factory, path);
  return object ? removeObject(factory, object) : factory;
}

describe("a new object", () => {
  it("is a machine with all fields, and with its front side to the arm", () => {
    const { factory, path } = addTo(exampleFactory, {
      kind: "machine",
      area: "bay",
      product: exampleWash,
    });

    // The dock is at the right side of the arm, so the machine is at the left side.
    expect(path).toBe("$.areas.bay.machines[0]");
    expect(factory.areas["bay"]?.machines).toEqual([
      {
        name: "wash-2",
        type: "wash",
        vendor: "Spulvana",
        model: "W2",
        plugin: "spulvana",
        address: "tcp://wash-2:502",
        position: [-0.7, 0],
        turn: 90,
      },
    ]);
  });

  it("gets a name that no place has", () => {
    const { factory } = addTo(
      exampleFactory,
      { kind: "machine", area: "bay", product: exampleWash },
      { placeNames: new Set(["wash-2"]) },
    );
    expect(factory.areas["bay"]?.machines).toMatchObject([{ name: "wash-3" }]);
  });

  it("is a row of places", () => {
    const { factory, path } = addTo(exampleFactory, {
      kind: "places",
      area: "bay",
      type: "reject",
    });
    expect(objectAt(factory, path)).toMatchObject({
      name: "reject-row-1",
      entry: { type: "reject", count: 4, position: [-0.6, 0], turn: 90 },
    });
  });

  it("is a dock with its entrance away from the arm, and with a name that is free in its area", () => {
    const { factory, path } = addTo(exampleFactory, { kind: "dock", area: "bay" });
    expect(objectAt(factory, path)).toMatchObject({
      name: "dock-2",
      entry: { position: [-0.65, 0], turn: 270 },
    });
  });

  it("is a storage rack with the planned time that it needs", () => {
    const times = { ...exampleFactory.planned_times, storage_move: undefined };
    const { factory, path } = addTo(
      { ...without(exampleFactory, "$.areas.machining.storage"), planned_times: times },
      { kind: "storage", area: "bay", product: exampleRobot },
    );
    expect(objectAt(factory, path)).toMatchObject({
      entry: {
        name: "storage-1",
        rows: 4,
        columns: 5,
        robot: { name: "storage-robot-1", address: "http://storage-robot-1:8080" },
      },
    });
    expect(factory.planned_times).toMatchObject({ arm_move: 17, storage_move: 10 });
  });

  it("does not change a planned time that is there", () => {
    const { factory } = addTo(
      exampleFactory,
      { kind: "storage", area: "bay", product: exampleRobot },
      { plannedTimes: { storage_move: 99 } },
    );
    expect(factory.planned_times.storage_move).toBe(10);
  });

  it("is a storage rack with a robot that has its own name", () => {
    const { factory } = addTo(exampleFactory, {
      kind: "storage",
      area: "bay",
      product: exampleRobot,
    });
    expect(factory.areas["bay"]?.storage?.robot.name).toBe("storage-robot-2");
  });

  it("is not a second storage rack in an area", () => {
    const addition: Addition = { kind: "storage", area: "machining", product: exampleRobot };
    expect(add(exampleFactory, addition, around)).toBeUndefined();
  });

  it("is an area with an arm and a dock for each vehicle, away from the other areas", () => {
    const { factory, path } = addTo(exampleFactory, { kind: "area", product: exampleArm });

    expect(path).toBe("$.areas.area-1");
    const area = factory.areas["area-1"];
    expect(area).toMatchObject({
      arm: { name: "arm-2", address: "/arm_2" },
      docks: [{ name: "dock-1" }],
    });
    const [x, y] = area?.arm.position ?? [0, 0];
    for (const { entry } of floorObjects(exampleFactory)) {
      expect(Math.hypot(x - entry.position[0], y - entry.position[1])).toBeGreaterThan(2);
    }
  });

  it("is a vehicle at a free dock", () => {
    const { factory } = addTo(exampleFactory, {
      kind: "vehicle",
      product: exampleVehicle,
      manager: exampleManager,
    });
    expect(factory.vehicles).toMatchObject([
      { name: "vehicle-1" },
      { name: "vehicle-2", vendor: "Trolvanti", model: "V1", start: "machining/dock-1" },
    ]);
    expect(factory.fleet_manager).toBe(exampleFactory.fleet_manager);
  });

  it("is a vehicle at the dock that is free, or at the first one", () => {
    const addition: Addition = {
      kind: "vehicle",
      product: exampleVehicle,
      manager: exampleManager,
    };
    const start = "machining/dock-1";
    const [vehicle] = exampleFactory.vehicles ?? never();
    const atFirst = { ...exampleFactory, vehicles: [{ ...(vehicle ?? never()), start }] };

    const two = addTo(atFirst, addition).factory;
    const three = addTo(two, addition).factory;

    expect(three.vehicles?.map((one) => one.start)).toEqual([start, "bay/dock-1", start]);
  });

  it("is the first vehicle, with its fleet manager and the planned time of a trip", () => {
    const times = { ...exampleFactory.planned_times, vehicle_trip: undefined };
    const { factory } = addTo(
      { ...without(exampleFactory, "$.vehicles[0]"), planned_times: times },
      { kind: "vehicle", product: exampleVehicle, manager: exampleManager },
    );
    expect(factory).toMatchObject({
      vehicles: [{ name: "vehicle-1" }],
      fleet_manager: { name: "fleet-1", address: "http://fleet-1:8080", plugin: "trolvanti" },
      planned_times: { vehicle_trip: { fixed: 5, per_meter: 2.6 } },
    });
  });

  it("is no vehicle in a factory without docks", () => {
    const factory = without(
      without(exampleFactory, "$.areas.bay.docks[0]"),
      "$.areas.machining.docks[0]",
    );
    const addition: Addition = {
      kind: "vehicle",
      product: exampleVehicle,
      manager: exampleManager,
    };
    expect(add(factory, addition, around)).toBeUndefined();
  });
});
