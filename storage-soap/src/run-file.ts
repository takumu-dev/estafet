import { readFileSync } from "node:fs";

import { z } from "zod";

import type { Rack } from "./storage.js";

/** The data that this program needs from the run file. See api/run-file/run.schema.json. */
const runFile = z.object({
  run: z.string(),
  places: z.array(z.object({ name: z.string(), x: z.number(), y: z.number(), z: z.number() })),
  storage_robots: z.array(
    z.object({
      name: z.string(),
      x: z.number(),
      y: z.number(),
      turn: z.number(),
      incoming: z.string(),
      outgoing: z.string(),
      cells: z.array(z.object({ place: z.string(), row: z.int().min(1), column: z.int().min(1) })),
      planned_move: z.number().positive(),
    }),
  ),
});

/** Where the fork must be for a place. See `AxisPositions` in api/world/world.proto. */
export interface PlacePosition {
  readonly along: number;
  /** The height of the surface below the part. */
  readonly surface: number;
  readonly reach: number;
}

export type RobotSettings =
  | {
      readonly kind: "settings";
      readonly run: string;
      readonly rack: Rack;
      readonly positions: ReadonlyMap<string, PlacePosition>;
      /** The planned time of one move in seconds. */
      readonly plannedMove: number;
    }
  | NotValid;

interface NotValid {
  readonly kind: "not_valid";
  readonly message: string;
}

/** Reads the settings of one storage robot from a run file. */
export function readSettingsFile(path: string, robot: string): RobotSettings {
  let text: string;
  try {
    text = readFileSync(path, "utf8");
  } catch (error) {
    return notValid(`The run file cannot be read: ${String(error)}`);
  }
  return readSettings(text, robot);
}

/** Reads the settings of one storage robot from the text of a run file. */
export function readSettings(text: string, robot: string): RobotSettings {
  let content: unknown;
  try {
    content = JSON.parse(text);
  } catch (error) {
    return notValid(`The run file is not JSON: ${String(error)}`);
  }
  const file = runFile.safeParse(content);
  if (!file.success) {
    return notValid(z.prettifyError(file.error));
  }
  const { run, places, storage_robots: robots } = file.data;
  const found = robots.find(({ name }) => name === robot);
  if (found === undefined) {
    return notValid(`The run has no storage robot ${robot}.`);
  }
  const { incoming, outgoing, cells, planned_move: plannedMove } = found;
  const positions = new Map<string, PlacePosition>();
  for (const name of [incoming, outgoing, ...cells.map(({ place }) => place)]) {
    const place = places.find((item) => item.name === name);
    if (place === undefined) {
      return notValid(`The run has no place ${name}.`);
    }
    const [x, y] = [place.x - found.x, place.y - found.y];
    const [cos, sin] = [Math.cos(found.turn), Math.sin(found.turn)];
    positions.set(name, {
      along: x * sin - y * cos,
      surface: place.z,
      reach: x * cos + y * sin,
    });
  }
  return { kind: "settings", run, rack: { incoming, outgoing, cells }, positions, plannedMove };
}

function notValid(message: string): NotValid {
  return { kind: "not_valid", message };
}
