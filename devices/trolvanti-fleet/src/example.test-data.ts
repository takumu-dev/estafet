// The factory of the example in the API folder. Only tests use this module.
import { readFileSync } from "node:fs";

import type { FleetSettings } from "./fleet.js";
import type { Point, Polygon } from "./geometry.js";
import type { Dock, VehicleSize } from "./roads.js";
import { readSettings } from "./run-file.js";

export const exampleText = readFileSync(
  new URL("../../../api/run-file/example-with-vehicles.json", import.meta.url),
  "utf8",
);

export const vehicleSize: VehicleSize = { length: 0.5, width: 0.4, clearance: 0.05 };

export function exampleFleet(): FleetSettings {
  const settings = readSettings(exampleText, "fleet-1");
  if (settings.kind === "not_valid") {
    throw new Error(settings.message);
  }
  return settings.fleet;
}

/** The areas of the arms, the machines and the racks of the example. */
export function exampleObstacles(): Polygon[] {
  const file = JSON.parse(exampleText) as { obstacles: { corners: [number, number][] }[] };
  return file.obstacles.map(({ corners }) => corners.map(([x, y]): Point => ({ x, y })));
}

export function dockNamed(settings: FleetSettings, name: string): Dock {
  const dock = settings.docks.find((other) => other.name === name);
  if (dock === undefined) {
    throw new Error(`The example has no dock ${name}.`);
  }
  return dock;
}
