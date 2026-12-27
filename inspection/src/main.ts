// Starts the program of one inspection machine.
import { writeFileSync } from "node:fs";
import { setTimeout as delay } from "node:timers/promises";
import { parseArgs } from "node:util";

import { createGrpcTransport } from "@connectrpc/connect-node";
import { followClock, RunClock } from "@estafet/common/clock";

import { Inspections } from "./inspections.js";
import { readSettingsFile } from "./run-file.js";
import { createServer } from "./server.js";
import { WorldPartPlace } from "./world-link.js";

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
  const settings = readSettingsFile(options["run-file"], machine);
  if (settings.kind === "not_valid") {
    console.error(settings.message);
    return 1;
  }

  const clock = new RunClock();
  const place = new WorldPartPlace(
    createGrpcTransport({ baseUrl: options["link-address"] }),
    machine,
  );
  const inspections = new Inspections(clock, place, settings.durations);
  // The log lines have the same fields as those of the other programs.
  const server = createServer(inspections, {
    base: { program: machine, run: settings.run },
    messageKey: "message",
    timestamp: () => `,"time":"${new Date().toISOString()}"`,
    formatters: { level: (level) => ({ level }) },
  });

  const stop = new AbortController();
  const stopped = new Promise<void>((resolve) => {
    for (const signal of ["SIGTERM", "SIGINT"] as const) {
      process.once(signal, () => {
        resolve();
      });
    }
  });
  const following = followClock({
    transport: createGrpcTransport({ baseUrl: options["clock-address"] }),
    program: machine,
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
  server.log.info("The inspection machine is ready.");

  await stopped;
  await inspections.stop(delay(orderLimitMs, undefined, { ref: false }));
  await server.close();
  stop.abort();
  await following;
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
