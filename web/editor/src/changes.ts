import type { Accepts, Area, Device, Factory, Places, Position, Vehicle } from "./factory.js";
import { minus, normalTurn, plus, round } from "./geometry.js";
import { floorObjectsOf, startAt, type FactoryObject, type FloorObject } from "./objects.js";
import { addressOf, type Product } from "./products.js";

/*
 * Each function returns a changed copy of the factory. A field that is undefined is absent in the file.
 */

type Change<Base> = <Entry extends Base>(entry: Entry) => Entry;

export function changeArea(factory: Factory, name: string, change: (area: Area) => Area): Factory {
  const area = factory.areas[name];
  return area ? { ...factory, areas: { ...factory.areas, [name]: change(area) } } : factory;
}

function changeItem<Item>(
  items: readonly Item[] | undefined,
  index: number,
  change: (item: Item) => Item,
): Item[] {
  return (items ?? []).map((item, at) => (at === index ? change(item) : item));
}

function changeEntry(
  factory: Factory,
  object: FloorObject,
  change: Change<{ name: string; position: Position }>,
): Factory {
  return changeArea(factory, object.area, (area) => {
    switch (object.kind) {
      case "arm":
        return { ...area, arm: change(area.arm) };
      case "machine":
        return { ...area, machines: changeItem(area.machines, object.index, change) };
      case "places":
        return { ...area, places: changeItem(area.places, object.index, change) };
      case "dock":
        return { ...area, docks: changeItem(area.docks, object.index, change) };
      case "storage":
        return area.storage ? { ...area, storage: change(area.storage) } : area;
    }
  });
}

/** Changes the device of an object. The device of a storage rack is its robot. */
function changeDevice(factory: Factory, object: FactoryObject, change: Change<Device>): Factory {
  switch (object.kind) {
    case "arm":
      return changeArea(factory, object.area, (area) => ({ ...area, arm: change(area.arm) }));
    case "machine":
      return changeArea(factory, object.area, (area) => ({
        ...area,
        machines: changeItem(area.machines, object.index, change),
      }));
    case "storage":
      return changeArea(factory, object.area, (area) =>
        area.storage
          ? { ...area, storage: { ...area.storage, robot: change(area.storage.robot) } }
          : area,
      );
    case "fleet manager":
      return factory.fleet_manager
        ? { ...factory, fleet_manager: change(factory.fleet_manager) }
        : factory;
    case "places":
    case "dock":
    case "vehicle":
    case "area":
      return factory;
  }
}

function changeVehicles(factory: Factory, change: (vehicle: Vehicle) => Vehicle): Factory {
  return factory.vehicles ? { ...factory, vehicles: factory.vehicles.map(change) } : factory;
}

function moveObject(factory: Factory, object: FloorObject, position: Position): Factory {
  return changeEntry(factory, object, (entry) => ({
    ...entry,
    position: [round(position[0]), round(position[1])],
  }));
}

/** Moves an area with all its objects. */
function moveArea(factory: Factory, name: string, by: Position): Factory {
  const area = factory.areas[name];
  return (area ? floorObjectsOf(name, area) : []).reduce(
    (changed, object) => moveObject(changed, object, plus(object.entry.position, by)),
    factory,
  );
}

/** Moves an object to a new position. An area moves with its arm. */
export function moveTo(factory: Factory, object: FactoryObject, position: Position): Factory {
  switch (object.kind) {
    case "area":
      return moveArea(factory, object.name, minus(position, object.entry.arm.position));
    case "vehicle":
    case "fleet manager":
      return factory;
    case "arm":
    case "machine":
    case "places":
    case "dock":
    case "storage":
      return moveObject(factory, object, position);
  }
}

export function turnObject(factory: Factory, object: FloorObject, degrees: number): Factory {
  // An arm has no front side, so its entry has no turn.
  return object.kind === "arm"
    ? factory
    : changeEntry(factory, object, (entry) => ({ ...entry, turn: normalTurn(degrees) }));
}

/** Starts a vehicle at a different dock. A vehicle that is already there takes the old dock. */
export function moveVehicle(factory: Factory, vehicle: Vehicle, start: string): Factory {
  return changeVehicles(factory, (entry) => {
    if (entry === vehicle) {
      return { ...entry, start };
    }
    return entry.start === start ? { ...entry, start: vehicle.start } : entry;
  });
}

/** Gives a device a new name. An address that the editor made changes with the name. */
function renameDevice(products: readonly Product[], name: string): Change<Device> {
  return (device) => {
    const product = products.find(
      (one) =>
        one.vendor === device.vendor &&
        one.model === device.model &&
        addressOf(one, device.name) === device.address,
    );
    return { ...device, name, ...(product && { address: addressOf(product, name) }) };
  };
}

/** Gives the robot of a storage rack a new name. */
export function renameRobot(
  factory: Factory,
  object: FactoryObject,
  name: string,
  products: readonly Product[],
): Factory {
  return changeDevice(factory, object, renameDevice(products, name));
}

/**
 * The names that an object cannot get. Two areas, or two docks of one area, with the same name are the
 * same one for the vehicles. The checks find all other names that are not unique.
 */
export function takenNames(factory: Factory, object: FactoryObject): string[] {
  const names =
    object.kind === "area"
      ? Object.keys(factory.areas)
      : object.kind === "dock"
        ? (factory.areas[object.area]?.docks ?? []).map((dock) => dock.name)
        : [];
  return names.filter((name) => name !== object.name);
}

/** Gives an object a new name. The factory does not change when the object cannot get the name. */
export function renameObject(
  factory: Factory,
  object: FactoryObject,
  name: string,
  products: readonly Product[],
): Factory {
  if (takenNames(factory, object).includes(name)) {
    return factory;
  }
  switch (object.kind) {
    case "arm":
    case "machine":
    case "fleet manager":
      return changeDevice(factory, object, renameDevice(products, name));
    case "places":
    case "storage":
      return changeEntry(factory, object, (entry) => ({ ...entry, name }));
    case "dock": {
      const renamed = changeEntry(factory, object, (entry) => ({ ...entry, name }));
      return replaceStart(renamed, startAt(object.area, object.name), startAt(object.area, name));
    }
    case "vehicle":
      return changeVehicles(factory, (entry) =>
        entry === object.entry ? { ...entry, name } : entry,
      );
    case "area":
      return renameArea(factory, object.name, name);
  }
}

function replaceStart(factory: Factory, from: string, to: string): Factory {
  return changeVehicles(factory, (vehicle) =>
    vehicle.start === from ? { ...vehicle, start: to } : vehicle,
  );
}

function renameArea(factory: Factory, from: string, to: string): Factory {
  const areas = Object.fromEntries(
    Object.entries(factory.areas).map(([name, area]) => [name === from ? to : name, area]),
  );
  return changeVehicles({ ...factory, areas }, (vehicle) =>
    vehicle.start.startsWith(startAt(from, ""))
      ? { ...vehicle, start: startAt(to, vehicle.start.slice(from.length + 1)) }
      : vehicle,
  );
}

/** Puts a different product in the place of a device. */
export function selectProduct(factory: Factory, object: FactoryObject, product: Product): Factory {
  if (object.kind === "vehicle") {
    return changeVehicles(factory, (vehicle) =>
      vehicle === object.entry
        ? { ...vehicle, vendor: product.vendor, model: product.model }
        : vehicle,
    );
  }
  return changeDevice(factory, object, (device) => ({
    ...device,
    vendor: product.vendor,
    model: product.model,
    plugin: product.plugin ?? "",
    address: addressOf(product, device.name),
    // The settings are only for the old plugin.
    settings: undefined,
    ...(object.kind === "machine" && product.type !== null && { type: product.type }),
  }));
}

/** Sets which parts a device can do. A limit that is undefined does not exist. */
export function setAccepts(factory: Factory, object: FactoryObject, accepts: Accepts): Factory {
  return changeDevice(factory, object, (device) => ({ ...device, accepts }));
}

export function setCells(
  factory: Factory,
  object: FactoryObject,
  cells: { rows?: number; columns?: number },
): Factory {
  return object.kind === "storage"
    ? changeArea(factory, object.area, (area) =>
        area.storage ? { ...area, storage: { ...area.storage, ...cells } } : area,
      )
    : factory;
}

export function setPlaces(
  factory: Factory,
  object: FactoryObject,
  places: Partial<Pick<Places, "count" | "type">>,
): Factory {
  return object.kind === "places"
    ? changeArea(factory, object.area, (area) => ({
        ...area,
        places: changeItem(area.places, object.index, (row) => ({ ...row, ...places })),
      }))
    : factory;
}

function without<Item>(items: readonly Item[] | undefined, index: number): Item[] {
  return (items ?? []).filter((_, at) => at !== index);
}

/** Removes an object. Each area has one arm, so the area goes with its arm. */
export function removeObject(factory: Factory, object: FactoryObject): Factory {
  switch (object.kind) {
    case "arm":
      return removeArea(factory, object.area);
    case "area":
      return removeArea(factory, object.name);
    case "machine":
      return changeArea(factory, object.area, (area) => ({
        ...area,
        machines: without(area.machines, object.index),
      }));
    case "places":
      return changeArea(factory, object.area, (area) => ({
        ...area,
        places: without(area.places, object.index),
      }));
    case "dock":
      return changeArea(factory, object.area, (area) => ({
        ...area,
        docks: without(area.docks, object.index),
      }));
    case "storage":
      return changeArea(factory, object.area, (area) => ({
        ...area,
        storage: undefined,
      }));
    case "vehicle": {
      const vehicles = without(factory.vehicles, object.index);
      return vehicles.length > 0 ? { ...factory, vehicles } : removeFleet(factory);
    }
    case "fleet manager":
      return removeFleet(factory);
  }
}

function removeArea(factory: Factory, name: string): Factory {
  const areas = Object.entries(factory.areas).filter(([area]) => area !== name);
  return { ...factory, areas: Object.fromEntries(areas) };
}

/** A factory without vehicles has no fleet manager, and the other way round. */
function removeFleet(factory: Factory): Factory {
  return { ...factory, vehicles: undefined, fleet_manager: undefined };
}

/** Tells if the user can remove an object. A factory has a minimum of one area. */
export function canRemove(factory: Factory, object: FactoryObject): boolean {
  const isLastArea = Object.keys(factory.areas).length === 1;
  return !(isLastArea && (object.kind === "area" || object.kind === "arm"));
}
