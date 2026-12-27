// Starts the program of one storage robot.
import { writeFileSync } from "node:fs";
import { setTimeout as delay } from "node:timers/promises";
import { parseArgs } from "node:util";

import { createGrpcTransport } from "@connectrpc/connect-node";
import { followClock, RunClock } from "@estafet/common/clock";
import { loggerOptions, untilStopped } from "@estafet/common/rest";
import { readSettingsFile } from "@estafet/common/run-file";

import { forkMover } from "./fork.js";
import { plannedMover } from "./planned-mover.js";
import { readSettings } from "./run-file.js";
import { createServer } from "./server.js";
import { Storage } from "./storage.js";
import { WorldAxes, WorldPlaces } from "./world-link.js";

/** How long the active order can continue after the stop, in milliseconds of real time. */
const orderLimitMs = 30_000;

const { positionals, values: options } = parseArgs({
  allowPositionals: true,
  options: {
    "run-file": { type: "string", default: "/run/estafet/run.json" },
    // The Compose file tells Docker to look for this file.
    "ready-file": { type: "string", default: "/tmp/ready" },
    port: { type: "string", default: "8080" },
    "clock-address": { type: "string", default: "http://world-clock:50052" },
    "link-address": { type: "string", default: "http://world-link:50051" },
    // Each move takes the planned time of the factory file, for a world without robots.
    "planned-moves": { type: "boolean", default: false },
  },
});

async function serve(robot: string): Promise<number> {
  const settings = readSettingsFile(options["run-file"], robot, readSettings);
  if (settings.kind === "not_valid") {
    console.error(settings.message);
    return 1;
  }

  const clock = new RunClock();
  const link = createGrpcTransport({ baseUrl: options["link-address"] });
  const places = new WorldPlaces(link);
  const movePart = options["planned-moves"]
    ? plannedMover(clock, (part, place) => places.putPart(part, place), settings.plannedMove)
    : forkMover(new WorldAxes(link, robot), places, settings.positions);
  const storage = new Storage(clock, settings.rack, places, movePart);
  const server = createServer(storage, loggerOptions(robot, settings.run));

  const stop = new AbortController();
  const stopped = untilStopped();
  const following = followClock({
    transport: createGrpcTransport({ baseUrl: options["clock-address"] }),
    program: robot,
    clock,
    signal: stop.signal,
    warn: (message) => {
      server.log.warn(message);
    },
  });
  // The time of the run is necessary for the first order.
  await Promise.race([clock.waitUntil(Number.MIN_VALUE), stopped]);
  await server.listen({ host: "0.0.0.0", port: Number(options.port) });
  writeFileSync(options["ready-file"], "");
  server.log.info("The storage robot is ready.");

  await stopped;
  await storage.stop(delay(orderLimitMs, undefined, { ref: false }));
  await server.close();
  stop.abort();
  await following;
  server.log.info("The storage robot stopped.");
  return 0;
}

const [robot] = positionals;
if (robot === undefined) {
  console.error("Give the name of the storage robot in the factory file.");
  process.exitCode = 1;
} else {
  process.exitCode = await serve(robot);
}
