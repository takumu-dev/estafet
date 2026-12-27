// Starts the program of the fleet manager.
import { writeFileSync } from "node:fs";
import { setTimeout as delay } from "node:timers/promises";
import { parseArgs } from "node:util";

import { createGrpcTransport } from "@connectrpc/connect-node";
import { followClock, Mailbox, RunClock } from "@estafet/common/clock";
import { connect } from "mqtt";

import { EventStream } from "./event-stream.js";
import { Fleet } from "./fleet.js";
import { MqttVehicleLink } from "./mqtt-link.js";
import { readSettingsFile } from "./run-file.js";
import { createServer, toMessage } from "./server.js";

/** How long the active transports can continue after the stop, in milliseconds of real time. */
const transportLimitMs = 30_000;

const { positionals, values: options } = parseArgs({
  allowPositionals: true,
  options: {
    "run-file": { type: "string", default: "/run/estafet/run.json" },
    // The Compose file tells Docker to look for this file.
    "ready-file": { type: "string", default: "/tmp/ready" },
    port: { type: "string", default: "8080" },
    "clock-address": { type: "string", default: "http://world-clock:50052" },
    "broker-address": { type: "string", default: "mqtt://vehicle-broker:1883" },
  },
});

async function serve(name: string): Promise<number> {
  const settings = readSettingsFile(options["run-file"], name);
  if (settings.kind === "not_valid") {
    console.error(settings.message);
    return 1;
  }

  const clock = new RunClock();
  const mailbox = new Mailbox();
  const events = new EventStream();
  const warn = (message: string): void => {
    server.log.warn(message);
  };
  // The client connects again by itself.
  const client = connect(options["broker-address"], { clientId: name, reconnectPeriod: 1000 });
  client.on("error", (error) => {
    warn(`No connection to the broker: ${error.message}`);
  });
  const link = new MqttVehicleLink({ client, vehicles: settings.vendors, clock, mailbox, warn });
  const fleet = new Fleet(clock, link, settings.fleet, (transport) => {
    const { order, part } = transport;
    const message = toMessage(transport);
    const { state, vehicle, dock, failure } = message;
    events.send(order, state, message);
    server.log.info(
      { order, part, state, vehicle, dock, failure },
      `The transport has the state ${state}.`,
    );
  });
  // The log lines have the same fields as those of the other programs.
  const server = createServer(fleet, events, {
    base: { program: name, run: settings.run },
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
    program: name,
    clock,
    signal: stop.signal,
    warn,
    takeNewReports: () => events.takeNewReports(),
    mailbox,
  });
  // The time of the run is necessary for the first transport.
  await Promise.race([clock.waitUntil(Number.MIN_VALUE), stopped]);
  await Promise.race([link.open(fleet), stopped]);
  await server.listen({ host: "0.0.0.0", port: Number(options.port) });
  writeFileSync(options["ready-file"], "");
  server.log.info("The fleet manager is ready.");

  await stopped;
  await fleet.stop(delay(transportLimitMs, undefined, { ref: false }));
  link.close();
  events.close();
  await server.close();
  await client.endAsync(true);
  stop.abort();
  await following;
  server.log.info("The fleet manager stopped.");
  return 0;
}

const [name] = positionals;
if (name === undefined) {
  console.error("Give the name of the fleet manager in the factory file.");
  process.exitCode = 1;
} else {
  process.exitCode = await serve(name);
}
