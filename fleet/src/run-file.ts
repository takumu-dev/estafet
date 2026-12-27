import { readFileSync } from "node:fs";

import { z } from "zod";

import type { FleetSettings } from "./fleet.js";
import { type Dock, Roads } from "./roads.js";

const point = z.tuple([z.number(), z.number()]).transform(([x, y]) => ({ x, y }));

/** The data that this program needs from the run file. See api/run-file/run.schema.json. */
const runFile = z.object({
  run: z.string(),
  places: z.array(
    z.object({
      name: z.string(),
      area: z.string(),
      x: z.number(),
      y: z.number(),
      turn: z.number(),
    }),
  ),
  obstacles: z.array(z.object({ corners: z.array(point).min(3) })),
  fleet: z.object({
    manager: z.object({ name: z.string() }),
    vehicles: z.array(z.object({ name: z.string(), vendor: z.string(), start: z.string() })).min(1),
    vehicle_size: z.object({ length: z.number(), width: z.number(), clearance: z.number() }),
    docks: z.array(z.object({ name: z.string(), approach_x: z.number(), approach_y: z.number() })),
    planned_trip: z.object({ fixed: z.number(), per_meter: z.number() }),
  }),
});

export type RunSettings =
  | {
      readonly kind: "settings";
      readonly run: string;
      readonly fleet: FleetSettings;
      /** The vendor of each vehicle. */
      readonly vendors: ReadonlyMap<string, string>;
    }
  | { readonly kind: "not_valid"; readonly message: string };

/** Reads the settings of the fleet manager from a run file. */
export function readSettingsFile(path: string, name: string): RunSettings {
  let text: string;
  try {
    text = readFileSync(path, "utf8");
  } catch (error) {
    return { kind: "not_valid", message: `The run file cannot be read: ${String(error)}` };
  }
  return readSettings(text, name);
}

/** Reads the settings of the fleet manager from the text of a run file. */
export function readSettings(text: string, name: string): RunSettings {
  let content: unknown;
  try {
    content = JSON.parse(text);
  } catch (error) {
    return { kind: "not_valid", message: `The run file is not JSON: ${String(error)}` };
  }
  const file = runFile.safeParse(content);
  if (!file.success) {
    return { kind: "not_valid", message: z.prettifyError(file.error) };
  }
  const { run, places, obstacles, fleet } = file.data;
  if (fleet.manager.name !== name) {
    return { kind: "not_valid", message: `The run has no fleet manager ${name}.` };
  }

  const placeOf = new Map(places.map((place) => [place.name, place]));
  const docks = new Map<string, Dock>();
  for (const { name: dock, approach_x: x, approach_y: y } of fleet.docks) {
    const place = placeOf.get(dock);
    if (place === undefined) {
      return { kind: "not_valid", message: `The run has no place for the dock ${dock}.` };
    }
    const { area, turn } = place;
    const position = { x: place.x, y: place.y };
    docks.set(dock, { name: dock, area, position, turn, approach: { x, y } });
  }
  const vehicles = new Map<string, Dock>();
  for (const vehicle of fleet.vehicles) {
    const dock = docks.get(vehicle.start);
    if (dock === undefined) {
      return { kind: "not_valid", message: `The run has no dock ${vehicle.start}.` };
    }
    vehicles.set(vehicle.name, dock);
  }
  const allDocks = [...docks.values()];
  const objects = obstacles.map(({ corners }) => corners);
  const roads = new Roads(objects, allDocks, fleet.vehicle_size);
  for (const from of allDocks) {
    const end = allDocks.find((to) => to.area !== from.area && roads.find(from, to) === undefined);
    if (end !== undefined) {
      const message = `The vehicles have no way from the dock ${from.name} to the dock ${end.name}.`;
      return { kind: "not_valid", message };
    }
  }
  return {
    kind: "settings",
    run,
    fleet: {
      roads,
      docks: allDocks,
      planned: { fixed: fleet.planned_trip.fixed, perMeter: fleet.planned_trip.per_meter },
      vehicles,
    },
    vendors: new Map(fleet.vehicles.map((vehicle) => [vehicle.name, vehicle.vendor])),
  };
}
