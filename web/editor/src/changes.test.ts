import { describe, expect, it } from "vitest";
import {
  canRemove,
  moveTo,
  moveVehicle,
  removeObject,
  renameObject,
  renameRobot,
  selectProduct,
  setAccepts,
  setCells,
  setPlaces,
  turnObject,
} from "./changes.js";
import {
  exampleCnc,
  exampleFactory,
  exampleOtherArm,
  exampleProducts,
  exampleVehicle,
} from "./example-factory.js";
import type { Factory } from "./factory.js";
import { allObjects, objectAt, type FactoryObject, type FloorObject } from "./objects.js";

function find(factory: Factory, path: string): FactoryObject {
  const object = objectAt(factory, path);
  if (!object) {
    throw new Error(`There is no object at ${path}.`);
  }
  return object;
}

function findOnFloor(factory: Factory, path: string): FloorObject {
  const object = find(factory, path);
  if (!("area" in object)) {
    throw new Error(`The object at ${path} is not on the floor.`);
  }
  return object;
}

/** The example with a second wash after the first one, and with a second vehicle. */
function withTwo(): Factory {
  const factory = structuredClone(exampleFactory);
  const [machine] = factory.areas["machining"]?.machines ?? [];
  const [vehicle] = factory.vehicles ?? [];
  if (!machine || !vehicle) {
    throw new Error("The example has a machine and a vehicle.");
  }
  factory.areas["machining"]?.machines?.push({ ...machine, name: "wash-2" });
  factory.vehicles?.push({ ...vehicle, name: "vehicle-2", start: "machining/dock-1" });
  return factory;
}

/** The factory as it is in the file, without the fields that are undefined. */
function inFile(factory: Factory): unknown {
  return JSON.parse(JSON.stringify(factory));
}

const wash = "$.areas.machining.machines[0]";
const rack = "$.areas.machining.places[0]";
const storage = "$.areas.machining.storage";

describe("a change of the factory", () => {
  it.each([wash, rack, storage, "$.areas.machining.docks[0]", "$.areas.machining.arm"])(
    "moves only the object at %s",
    (path) => {
      const changed = moveTo(exampleFactory, find(exampleFactory, path), [1.23456, -2]);

      expect(findOnFloor(changed, path).entry.position).toEqual([1.235, -2]);
      const others = (factory: Factory): FactoryObject[] =>
        allObjects(factory).filter((one) => one.path !== path && one.kind !== "area");
      expect(others(changed)).toEqual(others(exampleFactory));
    },
  );

  it("changes only one of two machines or vehicles", () => {
    const factory = withTwo();
    const moved = moveTo(factory, find(factory, wash), [1, 1]);
    expect(moved.areas["machining"]?.machines).toMatchObject([
      { name: "wash-1", position: [1, 1] },
      { name: "wash-2", position: [0.7, 4] },
    ]);

    const other = { ...exampleVehicle, model: "V2" };
    const changed = selectProduct(factory, find(factory, "$.vehicles[1]"), other);
    expect(changed.vehicles).toMatchObject([{ model: "V1" }, { model: "V2" }]);
  });

  it("gives a type only to a machine", () => {
    const arm = { ...exampleOtherArm, type: "arm" };
    const changed = selectProduct(exampleFactory, find(exampleFactory, "$.areas.bay.arm"), arm);
    expect(changed.areas["bay"]?.arm).toMatchObject({ plugin: exampleOtherArm.plugin });
    expect(changed.areas["bay"]?.arm).not.toHaveProperty("type");
  });

  it("writes 0 and not -0 into the file", () => {
    const changed = moveTo(exampleFactory, find(exampleFactory, wash), [-0.0001, 0]);
    expect(findOnFloor(changed, wash).entry.position).toEqual([0, 0]);
  });

  it("moves an area with all its objects", () => {
    const changed = moveTo(exampleFactory, find(exampleFactory, "$.areas.machining"), [1, 5]);

    expect(changed.areas["machining"]).toMatchObject({
      arm: { position: [1, 5] },
      machines: [{ position: [1.7, 5] }],
      places: [{ position: [1, 5.6] }],
      docks: [{ position: [0.65, 4.35] }],
      storage: { position: [0.35, 5] },
    });
    expect(changed.areas["bay"]).toEqual(exampleFactory.areas["bay"]);
  });

  it("turns an object, and keeps the angle below 360 degrees", () => {
    const turn = (degrees: number): FloorObject =>
      findOnFloor(turnObject(exampleFactory, findOnFloor(exampleFactory, wash), degrees), wash);

    expect([360, -90, 45].map((degrees) => turn(degrees).entry)).toMatchObject([
      { turn: 0 },
      { turn: 270 },
      { turn: 45 },
    ]);
  });

  it("does not turn an arm, because it has no front side", () => {
    const arm = findOnFloor(exampleFactory, "$.areas.bay.arm");
    expect(turnObject(exampleFactory, arm, 90)).toBe(exampleFactory);
  });

  it("changes the address of a device with its name", () => {
    const renamed = renameObject(
      exampleFactory,
      find(exampleFactory, "$.areas.machining.arm"),
      "big-arm",
      exampleProducts,
    );
    expect(renamed.areas["machining"]?.arm).toMatchObject({
      name: "big-arm",
      address: "/big_arm",
    });
  });

  it("keeps an address that the user wrote", () => {
    const own = structuredClone(exampleFactory);
    const [machine] = own.areas["machining"]?.machines ?? [];
    Object.assign(machine ?? {}, { address: "tcp://10.0.0.7:502" });

    const renamed = renameObject(own, find(own, wash), "wash-9", exampleProducts);

    expect(find(renamed, wash).entry).toMatchObject({
      name: "wash-9",
      address: "tcp://10.0.0.7:502",
    });
  });

  it("makes the new address in the form of the model", () => {
    const forms = [
      { ...exampleOtherArm, model: "200", address: "/{ros_name}" },
      { ...exampleOtherArm, address: "/{name}" },
    ];
    const path = "$.areas.bay.arm";
    const own = structuredClone(exampleFactory);
    // Without a hyphen in the name, the two forms give the same address.
    Object.assign(own.areas["bay"]?.arm ?? {}, { name: "arm", address: "/arm" });

    const renamed = renameObject(own, find(own, path), "big-arm", forms);

    expect(renamed.areas["bay"]?.arm.address).toBe("/big-arm");
  });

  it("gives the storage rack and its robot different names", () => {
    const rackRenamed = renameObject(
      exampleFactory,
      find(exampleFactory, storage),
      "shelf",
      exampleProducts,
    );
    const both = renameRobot(rackRenamed, find(rackRenamed, storage), "lift", exampleProducts);

    expect(both.areas["machining"]?.storage).toMatchObject({
      name: "shelf",
      robot: { name: "lift", address: "http://lift:8080" },
    });
  });

  it("keeps the start of a vehicle when its dock or its area gets a new name", () => {
    const dock = find(exampleFactory, "$.areas.bay.docks[0]");
    const dockRenamed = renameObject(exampleFactory, dock, "dock-9", exampleProducts);
    const area = find(dockRenamed, "$.areas.bay");
    const both = renameObject(dockRenamed, area, "hall", exampleProducts);

    expect(both.vehicles).toMatchObject([{ start: "hall/dock-9" }]);
    expect(Object.keys(both.areas)).toEqual(["machining", "hall"]);
  });

  it("does not give a dock the name of a different dock in its area", () => {
    const area = exampleFactory.areas["bay"];
    if (!area) {
      throw new Error("The example has a bay.");
    }
    const docks = [...(area.docks ?? []), { name: "dock-2", position: [0, 1] as [number, number] }];
    const factory = {
      ...exampleFactory,
      areas: { ...exampleFactory.areas, bay: { ...area, docks } },
    };
    const dock = find(factory, "$.areas.bay.docks[0]");
    expect(renameObject(factory, dock, "dock-2", exampleProducts)).toBe(factory);
  });

  it("does not give an area the name of a different area", () => {
    const area = find(exampleFactory, "$.areas.bay");
    expect(renameObject(exampleFactory, area, "machining", exampleProducts)).toBe(exampleFactory);
  });

  it("renames a vehicle and the fleet manager", () => {
    const first = renameObject(
      exampleFactory,
      find(exampleFactory, "$.vehicles[0]"),
      "van",
      exampleProducts,
    );
    const both = renameObject(first, find(first, "$.fleet_manager"), "boss", exampleProducts);

    expect(both).toMatchObject({
      vehicles: [{ name: "van" }],
      fleet_manager: { name: "boss", address: "http://boss:8080" },
    });
  });

  it("fills in the plugin, the address and the type of a new product", () => {
    const own = setAccepts(exampleFactory, find(exampleFactory, wash), { max_mass: 2 });
    const withSettings = structuredClone(own);
    const [machine] = withSettings.areas["machining"]?.machines ?? [];
    Object.assign(machine ?? {}, { settings: { unit: 7 } });

    const changed = selectProduct(withSettings, find(withSettings, wash), exampleCnc);

    expect(inFile(changed)).toHaveProperty("areas.machining.machines", [
      {
        name: "wash-1",
        type: "cnc",
        vendor: "Frasmark",
        model: "M5",
        plugin: "frasmark",
        address: "opc.tcp://wash-1:4840",
        accepts: { max_mass: 2 },
        position: [0.7, 4],
        turn: 270,
      },
    ]);
  });

  it("gives an arm no type with a new product", () => {
    const arm = find(exampleFactory, "$.areas.machining.arm");
    const changed = selectProduct(exampleFactory, arm, exampleOtherArm);
    expect(changed.areas["machining"]?.arm).not.toHaveProperty("type");
  });

  it("sets what a device accepts, and removes a limit that is undefined", () => {
    const arm = find(exampleFactory, "$.areas.machining.arm");
    const changed = setAccepts(exampleFactory, arm, {
      shapes: ["tube"],
      max_width: undefined,
      max_mass: 3,
    });
    expect(inFile(changed)).toHaveProperty("areas.machining.arm.accepts", {
      shapes: ["tube"],
      max_mass: 3,
    });
  });

  it("sets what the robot of a storage rack accepts", () => {
    const changed = setAccepts(exampleFactory, find(exampleFactory, storage), { max_mass: 3 });
    expect(changed.areas["machining"]?.storage?.robot.accepts).toEqual({ max_mass: 3 });
  });

  it("sets the cells of a storage rack and the places of a row", () => {
    const cells = setCells(exampleFactory, find(exampleFactory, storage), { rows: 6 });
    const both = setPlaces(cells, find(cells, rack), { count: 2, type: "reject" });

    expect(both.areas["machining"]).toMatchObject({
      storage: { rows: 6, columns: 5 },
      places: [{ name: "rack", count: 2, type: "reject" }],
    });
  });

  it("exchanges two vehicles when the dock is not free", () => {
    const [vehicle] = exampleFactory.vehicles ?? [];
    const other = {
      name: "vehicle-2",
      vendor: "Trolvanti",
      model: "V1",
      start: "machining/dock-1",
    };
    if (!vehicle) {
      throw new Error("The example has a vehicle.");
    }
    const factory = { ...exampleFactory, vehicles: [vehicle, other] };

    expect(moveVehicle(factory, vehicle, "machining/dock-1").vehicles).toMatchObject([
      { name: "vehicle-1", start: "machining/dock-1" },
      { name: "vehicle-2", start: "bay/dock-1" },
    ]);
  });
});

describe("the removal of an object", () => {
  it.each([
    [wash, "areas.machining.machines", []],
    [rack, "areas.machining.places", []],
    ["$.areas.machining.docks[0]", "areas.machining.docks", []],
  ])("removes the object at %s", (path, property, rest) => {
    const changed = removeObject(exampleFactory, find(exampleFactory, path));
    expect(inFile(changed)).toHaveProperty(property, rest);
  });

  it("keeps the other machines and vehicles", () => {
    const factory = withTwo();
    const one = removeObject(factory, find(factory, "$.areas.machining.machines[1]"));
    const both = removeObject(one, find(one, "$.vehicles[1]"));
    expect(both).toEqual(exampleFactory);
  });

  it("removes a storage rack", () => {
    const changed = removeObject(exampleFactory, find(exampleFactory, storage));
    expect(inFile(changed)).not.toHaveProperty("areas.machining.storage");
  });

  it.each(["$.areas.bay", "$.areas.bay.arm"])("removes the area with %s", (path) => {
    const changed = removeObject(exampleFactory, find(exampleFactory, path));
    expect(Object.keys(changed.areas)).toEqual(["machining"]);
  });

  it.each(["$.vehicles[0]", "$.fleet_manager"])(
    "removes the full transport with the last vehicle or with %s",
    (path) => {
      const changed = inFile(removeObject(exampleFactory, find(exampleFactory, path)));
      expect(changed).not.toHaveProperty("vehicles");
      expect(changed).not.toHaveProperty("fleet_manager");
    },
  );

  it("keeps the last area", () => {
    const last = removeObject(exampleFactory, find(exampleFactory, "$.areas.machining"));

    expect(canRemove(exampleFactory, find(exampleFactory, "$.areas.bay"))).toBe(true);
    expect(canRemove(last, find(last, "$.areas.bay"))).toBe(false);
    expect(canRemove(last, find(last, "$.areas.bay.arm"))).toBe(false);
    expect(canRemove(last, find(last, "$.areas.bay.docks[0]"))).toBe(true);
  });
});
