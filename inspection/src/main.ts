// Starts the program of one inspection machine.
import { writeFileSync } from "node:fs";
import { setTimeout as delay } from "node:timers/promises";
import { parseArgs } from "node:util";

import { createGrpcTransport } from "@connectrpc/connect-node";
import { followClock, RunClock } from "@estafet/common/clock";
import { loggerOptions, untilStopped } from "@estafet/common/rest";
import { readSettingsFile } from "@estafet/common/run-file";

import { Inspections } from "./inspections.js";
import { readSettings } from "./run-file.js";
import { createServer } from "./server.js";
import { WorldPartPlace, WorldStateDisplay } from "./world-link.js";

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
  },
});

async function serve(machine: string): Promise<number> {
  const settings = readSettingsFile(options["run-file"], machine, readSettings);
  if (settings.kind === "not_valid") {
    console.error(settings.message);
    return 1;
  }

  const clock = new RunClock();
  const link = createGrpcTransport({ baseUrl: options["link-address"] });
  const place = new WorldPartPlace(link, machine);
  const display = new WorldStateDisplay(link, machine);
  const inspections = new Inspections(clock, place, settings.durations, (inspection) => {
    display.show(inspection);
  });
  const server = createServer(inspections, loggerOptions(machine, settings.run));

  const stop = new AbortController();
  const stopped = untilStopped();
  const warn = (message: string): void => {
    server.log.warn(message);
  };
  const displaying = display.run(stop.signal, warn);
  const following = followClock({
    transport: createGrpcTransport({ baseUrl: options["clock-address"] }),
    program: machine,
    clock,
    signal: stop.signal,
    warn,
  });
  // The time of the run is necessary for the first order.
  await Promise.race([clock.waitUntil(Number.MIN_VALUE), stopped]);
  await server.listen({ host: "0.0.0.0", port: Number(options.port) });
  writeFileSync(options["ready-file"], "");
  server.log.info("The inspection machine is ready.");

  await stopped;
  await inspections.stop(delay(orderLimitMs, undefined, { ref: false }));
  await server.close();
  stop.abort();
  await Promise.all([following, displaying]);
  server.log.info("The inspection machine stopped.");
  return 0;
}

const [machine] = positionals;
if (machine === undefined) {
  console.error("Give the name of the machine in the factory file.");
  process.exitCode = 1;
} else {
  process.exitCode = await serve(machine);
}
