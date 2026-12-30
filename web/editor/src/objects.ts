import type { Area, Device, Dock, Factory, Machine, Places, Storage, Vehicle } from "./factory.js";

interface InArea {
  /** Where the object is in the factory file, for example $.areas.machining.machines[0]. */
  readonly path: string;
  readonly name: string;
  readonly area: string;
}

/** An object with its own position on the floor. */
export type FloorObject =
  | (InArea & { readonly kind: "arm"; readonly entry: Area["arm"] })
  | (InArea & { readonly kind: "machine"; readonly index: number; readonly entry: Machine })
  | (InArea & { readonly kind: "places"; readonly index: number; readonly entry: Places })
  | (InArea & { readonly kind: "dock"; readonly index: number; readonly entry: Dock })
  | (InArea & { readonly kind: "storage"; readonly entry: Storage });

export interface VehicleObject {
  readonly kind: "vehicle";
  readonly path: string;
  readonly name: string;
  readonly index: number;
  readonly entry: Vehicle;
}

export interface FleetManagerObject {
  readonly kind: "fleet manager";
  readonly path: string;
  readonly name: string;
  readonly entry: Device;
}

export interface AreaObject {
  readonly kind: "area";
  readonly path: string;
  readonly name: string;
  readonly entry: Area;
}

/** All that a person can select in the editor. */
export type FactoryObject = FloorObject | VehicleObject | FleetManagerObject | AreaObject;

export function floorObjectsOf(area: string, entry: Area): FloorObject[] {
  const path = `$.areas.${area}`;
  const { arm, machines = [], places = [], docks = [], storage } = entry;
  return [
    { kind: "arm", path: `${path}.arm`, name: arm.name, area, entry: arm },
    ...machines.map((machine, index) => ({
      kind: "machine" as const,
      path: `${path}.machines[${String(index)}]`,
      name: machine.name,
      area,
      index,
      entry: machine,
    })),
    ...places.map((row, index) => ({
      kind: "places" as const,
      path: `${path}.places[${String(index)}]`,
      name: row.name,
      area,
      index,
      entry: row,
    })),
    ...docks.map((dock, index) => ({
      kind: "dock" as const,
      path: `${path}.docks[${String(index)}]`,
      name: dock.name,
      area,
      index,
      entry: dock,
    })),
    ...(storage
      ? [
          {
            kind: "storage" as const,
            path: `${path}.storage`,
            name: storage.name,
            area,
            entry: storage,
          },
        ]
      : []),
  ];
}

/** All objects with a position on the floor. */
export function floorObjects(factory: Factory): FloorObject[] {
  return Object.entries(factory.areas).flatMap(([area, entry]) => floorObjectsOf(area, entry));
}

/** All objects of the factory. Each area comes before its objects. */
export function allObjects(factory: Factory): FactoryObject[] {
  const { fleet_manager: manager, vehicles = [] } = factory;
  return [
    ...Object.entries(factory.areas).flatMap(([name, entry]): FactoryObject[] => [
      { kind: "area", path: `$.areas.${name}`, name, entry },
      ...floorObjectsOf(name, entry),
    ]),
    ...(manager
      ? [
          {
            kind: "fleet manager" as const,
            path: "$.fleet_manager",
            name: manager.name,
            entry: manager,
          },
        ]
      : []),
    ...vehicles.map((vehicle, index) => ({
      kind: "vehicle" as const,
      path: `$.vehicles[${String(index)}]`,
      name: vehicle.name,
      index,
      entry: vehicle,
    })),
  ];
}

/** The object at a path, or the object that contains the value at this path. */
export function objectAt(factory: Factory, path: string): FactoryObject | undefined {
  return allObjects(factory)
    .filter((object) => path === object.path || /^[.[]/.test(remainder(path, object.path)))
    .at(-1);
}

/** The rest of a path after its start, or an empty text when it starts in a different way. */
function remainder(path: string, start: string): string {
  return path.startsWith(start) ? path.slice(start.length) : "";
}

/** The device of an object. The device of a storage rack is its robot. */
export function deviceOf(object: FactoryObject): Device | undefined {
  switch (object.kind) {
    case "arm":
    case "machine":
    case "fleet manager":
      return object.entry;
    case "storage":
      return object.entry.robot;
    case "places":
    case "dock":
    case "vehicle":
    case "area":
      return undefined;
  }
}

/** A name that stays the same when a different object is added or removed. */
export function keyOf(object: FactoryObject): string {
  return `${object.kind}/${"area" in object ? object.area : ""}/${object.name}`;
}

/** How the factory file names the dock where a vehicle starts. */
export function startAt(area: string, dock: string): string {
  return `${area}/${dock}`;
}

/** The dock where a vehicle is at the start. It is undefined when there is no such dock. */
export function startOf(factory: Factory, vehicle: Vehicle): FloorObject | undefined {
  return floorObjects(factory).find(
    (object) => object.kind === "dock" && startAt(object.area, object.name) === vehicle.start,
  );
}
