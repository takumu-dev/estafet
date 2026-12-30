import { changeArea } from "./changes.js";
import type { Area, Factory, PlannedTimes, Places, PlaceType, Position } from "./factory.js";
import { freest, normalTurn, plus, pointAt, snap } from "./geometry.js";
import { allObjects, deviceOf, floorObjects, startAt } from "./objects.js";
import { makeDevice, type Product } from "./products.js";

/** What the user can add to a factory. */
export type Addition =
  | { readonly kind: "machine"; readonly area: string; readonly product: Product }
  | { readonly kind: "places"; readonly area: string; readonly type: PlaceType }
  | { readonly kind: "dock"; readonly area: string }
  | { readonly kind: "storage"; readonly area: string; readonly product: Product }
  | { readonly kind: "area"; readonly product: Product }
  | { readonly kind: "vehicle"; readonly product: Product; readonly manager: Product };

/** What the additions need to know in addition to the factory. */
export interface Surroundings {
  /** The names of the places in the factory. The checks make them from the names of the rows. */
  readonly placeNames: ReadonlySet<string>;
  /** The planned times of the standard factory, for a factory that has no such time. */
  readonly plannedTimes: Partial<PlannedTimes>;
}

/** The changed factory, and where the new object is in it. */
export interface Added {
  readonly factory: Factory;
  readonly path: string;
}

/** The directions from an arm to its objects, in degrees. The first ones are the best ones. */
const directions = [0, 180, 90, 270, 45, 135, 225, 315] as const;
/** From the arm to the center of a machine, a row, a dock or a rack, in metres. */
const spaces = { machine: 0.7, places: 0.6, dock: 0.65, storage: 0.65 } as const;
/** From the arm of an area to the arm of the next one, in metres. */
const areaSpace = 4;
/** Where the docks of a new area are, relative to its arm. */
const dockOffsets: readonly Position[] = [
  [-0.35, -0.65],
  [0.35, -0.65],
];
const rowCount = 4;
const cells = { rows: 4, columns: 5 } as const;

/** Adds an object at a free position. It is undefined when the factory cannot have the object. */
export function add(factory: Factory, addition: Addition, around: Surroundings): Added | undefined {
  switch (addition.kind) {
    case "machine":
      return addMachine(factory, addition.area, addition.product, around);
    case "places":
      return addPlaces(factory, addition.area, addition.type, around);
    case "dock":
      return addDock(factory, addition.area);
    case "storage":
      return addStorage(factory, addition.area, addition.product, around);
    case "area":
      return addArea(factory, addition.product, around);
    case "vehicle":
      return addVehicle(factory, addition.product, addition.manager, around);
  }
}

function usedNames(factory: Factory, { placeNames }: Surroundings): ReadonlySet<string> {
  const names = allObjects(factory)
    // The docks of two areas can have the same name.
    .filter((object) => object.kind !== "dock")
    .flatMap((object) => [object.name, deviceOf(object)?.name ?? object.name]);
  return new Set([...names, ...placeNames]);
}

function freeName(base: string, used: ReadonlySet<string>): string {
  let number = 1;
  while (used.has(`${base}-${String(number)}`)) {
    number += 1;
  }
  return `${base}-${String(number)}`;
}

/** A free position beside the arm of an area, and the direction from the arm to it. */
function besideArm(area: Area, space: number): { position: Position; direction: number } {
  const others = [
    area.arm.position,
    ...[
      ...(area.machines ?? []),
      ...(area.places ?? []),
      ...(area.docks ?? []),
      ...(area.storage ? [area.storage] : []),
    ].map((entry) => entry.position),
  ];
  const positions = directions.map((direction) =>
    snap(pointAt(area.arm.position, direction, space)),
  );
  const position = freest(positions, others);
  return { position, direction: directions[positions.indexOf(position)] ?? 0 };
}

/** The turn of an object with its front side to the arm. */
function towardsArm(direction: number): number {
  return normalTurn(direction + 270);
}

function addMachine(
  factory: Factory,
  areaName: string,
  product: Product,
  around: Surroundings,
): Added | undefined {
  const area = factory.areas[areaName];
  if (!area || product.type === null) {
    return undefined;
  }
  const { position, direction } = besideArm(area, spaces.machine);
  const machine = {
    ...makeDevice(product, freeName(product.type, usedNames(factory, around))),
    type: product.type,
    position,
    turn: towardsArm(direction),
  };
  const machines = [...(area.machines ?? []), machine];
  return {
    factory: changeArea(factory, areaName, (entry) => ({ ...entry, machines })),
    path: `$.areas.${areaName}.machines[${String(machines.length - 1)}]`,
  };
}

function addPlaces(
  factory: Factory,
  areaName: string,
  type: PlaceType,
  around: Surroundings,
): Added | undefined {
  const area = factory.areas[areaName];
  if (!area) {
    return undefined;
  }
  const { position, direction } = besideArm(area, spaces.places);
  const row: Places = {
    name: freeName(`${type}-row`, usedNames(factory, around)),
    type,
    count: rowCount,
    position,
    turn: towardsArm(direction),
  };
  const places = [...(area.places ?? []), row];
  return {
    factory: changeArea(factory, areaName, (entry) => ({ ...entry, places })),
    path: `$.areas.${areaName}.places[${String(places.length - 1)}]`,
  };
}

function addDock(factory: Factory, areaName: string): Added | undefined {
  const area = factory.areas[areaName];
  if (!area) {
    return undefined;
  }
  const { position, direction } = besideArm(area, spaces.dock);
  const used = new Set((area.docks ?? []).map((dock) => dock.name));
  const docks = [
    ...(area.docks ?? []),
    // The vehicle comes in from the side that is away from the arm.
    { name: freeName("dock", used), position, turn: normalTurn(direction + 90) },
  ];
  return {
    factory: changeArea(factory, areaName, (entry) => ({ ...entry, docks })),
    path: `$.areas.${areaName}.docks[${String(docks.length - 1)}]`,
  };
}

function addStorage(
  factory: Factory,
  areaName: string,
  product: Product,
  around: Surroundings,
): Added | undefined {
  const area = factory.areas[areaName];
  if (!area || area.storage) {
    return undefined;
  }
  const { position, direction } = besideArm(area, spaces.storage);
  const used = usedNames(factory, around);
  const storage = {
    name: freeName("storage", used),
    ...cells,
    position,
    turn: towardsArm(direction),
    robot: makeDevice(product, freeName("storage-robot", used)),
  };
  return {
    factory: withPlannedTime(
      changeArea(factory, areaName, (entry) => ({ ...entry, storage })),
      "storage_move",
      around,
    ),
    path: `$.areas.${areaName}.storage`,
  };
}

function withPlannedTime(
  factory: Factory,
  field: "storage_move" | "vehicle_trip",
  { plannedTimes }: Surroundings,
): Factory {
  const times = factory.planned_times;
  return { ...factory, planned_times: { ...times, [field]: times[field] ?? plannedTimes[field] } };
}

function addArea(factory: Factory, product: Product, around: Surroundings): Added {
  const used = usedNames(factory, around);
  const name = freeName("area", used);
  const others = floorObjects(factory).map((object) => object.entry.position);
  const position = freestArea(others);
  const docks = dockOffsets.slice(0, factory.vehicles?.length ?? 0).map((offset, index) => ({
    name: `dock-${String(index + 1)}`,
    position: plus(position, offset),
  }));
  const area: Area = {
    arm: { ...makeDevice(product, freeName("arm", used)), position },
    ...(docks.length > 0 && { docks }),
  };
  return {
    factory: { ...factory, areas: { ...factory.areas, [name]: area } },
    path: `$.areas.${name}`,
  };
}

/** The free position for a new area that is the nearest to the other areas. */
function freestArea(others: readonly Position[]): Position {
  const columns = others.map(([x]) => Math.round(x / areaSpace));
  const rows = others.map(([, y]) => Math.round(y / areaSpace));
  const isFree = ([x, y]: Position): boolean =>
    others.every(([otherX, otherY]) => Math.hypot(x - otherX, y - otherY) >= areaSpace / 2);
  const [firstColumn, firstRow] = [Math.min(...columns), Math.min(...rows)];
  const [lastColumn, lastRow] = [Math.max(...columns), Math.max(...rows)];
  for (let row = firstRow; row <= lastRow; row += 1) {
    for (let column = firstColumn; column <= lastColumn; column += 1) {
      const position: Position = [column * areaSpace, row * areaSpace];
      if (isFree(position)) {
        return position;
      }
    }
  }
  return [(lastColumn + 1) * areaSpace, firstRow * areaSpace];
}

function addVehicle(
  factory: Factory,
  product: Product,
  manager: Product,
  around: Surroundings,
): Added | undefined {
  const used = usedNames(factory, around);
  const starts = floorObjects(factory)
    .filter((object) => object.kind === "dock")
    .map((dock) => startAt(dock.area, dock.name));
  const taken = new Set(factory.vehicles?.map((vehicle) => vehicle.start));
  const start = starts.find((one) => !taken.has(one)) ?? starts[0];
  if (start === undefined) {
    return undefined;
  }
  const vehicles = [
    ...(factory.vehicles ?? []),
    { name: freeName("vehicle", used), vendor: product.vendor, model: product.model, start },
  ];
  return {
    factory: withPlannedTime(
      {
        ...factory,
        fleet_manager: factory.fleet_manager ?? makeDevice(manager, freeName("fleet", used)),
        vehicles,
      },
      "vehicle_trip",
      around,
    ),
    path: `$.vehicles[${String(vehicles.length - 1)}]`,
  };
}
