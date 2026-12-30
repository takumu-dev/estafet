import type {
  EditorSource,
  FactoryCheck,
  OpenedFactory,
  Point,
  SaveResult,
  Shape,
} from "./editor-source.js";
import type { Factory } from "./factory.js";
import { floorObjects, type FloorObject } from "./objects.js";
import type { Product } from "./products.js";

/** A small factory with one object of each kind. */
export const exampleFactory: Factory = {
  version: 1,
  name: "standard",
  planned_times: { arm_move: 17, storage_move: 10, vehicle_trip: { fixed: 5, per_meter: 2.6 } },
  longest_delay: 600,
  areas: {
    machining: {
      arm: {
        name: "arm-1",
        vendor: "Brontavel",
        model: "B6",
        plugin: "brontavel",
        address: "/arm_1",
        accepts: { max_width: 0.06, max_mass: 1 },
        position: [0, 4],
      },
      machines: [
        {
          name: "wash-1",
          type: "wash",
          vendor: "Spulvana",
          model: "W2",
          plugin: "spulvana",
          address: "tcp://wash-1:502",
          position: [0.7, 4],
          turn: 270,
        },
      ],
      places: [{ name: "rack", type: "waiting", count: 6, position: [0, 4.6] }],
      docks: [{ name: "dock-1", position: [-0.35, 3.35] }],
      storage: {
        name: "storage",
        rows: 4,
        columns: 5,
        position: [-0.65, 4],
        turn: 90,
        robot: {
          name: "storage-robot-1",
          vendor: "Stavrack",
          model: "H20",
          plugin: "stavrack",
          address: "http://storage-robot-1:8080",
        },
      },
    },
    bay: {
      arm: {
        name: "arm-3",
        vendor: "Grumholt",
        model: "300",
        plugin: "grumholt",
        address: "tcp://arm-3:4001",
        position: [0, 0],
      },
      docks: [{ name: "dock-1", position: [0.65, 0], turn: 90 }],
    },
  },
  fleet_manager: {
    name: "fleet-1",
    vendor: "Trolvanti",
    model: "Fleet",
    plugin: "trolvanti",
    address: "http://fleet-1:8080",
  },
  vehicles: [{ name: "vehicle-1", vendor: "Trolvanti", model: "V1", start: "bay/dock-1" }],
};

function product(
  kind: Product["kind"],
  vendor: string,
  model: string,
  address: string | null,
  type: string | null = null,
): Product {
  const plugin = kind === "VEHICLE" ? null : vendor.toLowerCase();
  return { kind, vendor, model, plugin, type, address };
}

export const exampleArm = product("ARM", "Brontavel", "B6", "/{ros_name}");
export const exampleOtherArm = product("ARM", "Grumholt", "300", "tcp://{name}:4001");
export const exampleWash = product("MACHINE", "Spulvana", "W2", "tcp://{name}:502", "wash");
export const exampleCnc = product("MACHINE", "Frasmark", "M5", "opc.tcp://{name}:4840", "cnc");
export const exampleRobot = product("STORAGE_ROBOT", "Stavrack", "H20", "http://{name}:8080");
export const exampleManager = product("FLEET_MANAGER", "Trolvanti", "Fleet", "http://{name}:8080");
export const exampleVehicle = product("VEHICLE", "Trolvanti", "V1", null);

export const exampleProducts: readonly Product[] = [
  exampleArm,
  exampleOtherArm,
  exampleCnc,
  exampleWash,
  exampleRobot,
  exampleManager,
  exampleVehicle,
];

const square: Point[] = [
  { x: -0.2, y: -0.2 },
  { x: 0.2, y: -0.2 },
  { x: 0.2, y: 0.2 },
  { x: -0.2, y: 0.2 },
];

function shapeOf(object: FloorObject): Shape {
  return {
    path: object.path,
    outlines: [square],
    entrance: object.kind === "dock" ? square : [],
    places: object.kind === "arm" ? [] : [{ name: object.name, x: 0, y: 0 }],
    reach: object.kind === "arm" ? 0.745 : null,
  };
}

/** A check that only finds two objects at one position. */
export function exampleCheck(factory: Factory): FactoryCheck {
  const objects = floorObjects(factory);
  const errors = objects.flatMap((one, index) =>
    objects
      .slice(index + 1)
      .filter((other) => String(one.entry.position) === String(other.entry.position))
      .map((other) => ({
        text: `The objects ${one.name} and ${other.name} touch each other.`,
        paths: [one.path, other.path],
      })),
  );
  return {
    errors,
    hints: ["The factory has no reject place."],
    objects: objects.map(shapeOf),
    scenarios: [
      { name: "one-part", problems: [] },
      { name: "storage", problems: ["The area bay has 0 bay places."] },
    ],
  };
}

/** Keeps the factories in memory, as the editor program does it with files. */
export class ExampleSource implements EditorSource {
  readonly factories = new Map<string, Factory>([["standard", exampleFactory]]);

  readFactories(): ReturnType<EditorSource["readFactories"]> {
    const names = [...this.factories.keys()].sort();
    return Promise.resolve(names.map((name) => ({ name, isReadOnly: name === "standard" })));
  }

  readProducts(): ReturnType<EditorSource["readProducts"]> {
    return Promise.resolve([...exampleProducts]);
  }

  openFactory(name: string): Promise<OpenedFactory> {
    const factory = this.factories.get(name);
    return Promise.resolve(
      factory
        ? { kind: "factory", factory, revision: JSON.stringify(factory) }
        : { kind: "problems", problems: [`${name}.yaml cannot be read: it is wrong`] },
    );
  }

  checkFactory(factory: Factory): Promise<FactoryCheck> {
    return Promise.resolve(exampleCheck(factory));
  }

  saveFactory(name: string, factory: Factory, revision: string | undefined): Promise<SaveResult> {
    const file = this.factories.get(name);
    if (revision !== (file && JSON.stringify(file))) {
      const text = file ? `The file ${name}.yaml is a different one.` : "There is no such file.";
      return Promise.resolve({ kind: "refused", errors: [{ text, paths: [] }] });
    }
    const { errors } = exampleCheck(factory);
    if (errors.length > 0) {
      return Promise.resolve({ kind: "refused", errors });
    }
    const saved = { ...factory, name };
    this.factories.set(name, saved);
    return Promise.resolve({ kind: "saved", revision: JSON.stringify(saved) });
  }
}
