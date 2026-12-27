// The link operates with a real broker, and a client that plays the vehicle.
import { once } from "node:events";
import { readFileSync } from "node:fs";
import { type AddressInfo, createServer, type Server } from "node:net";

import { Mailbox, RunClock } from "@estafet/common/clock";
import { Aedes } from "aedes";
import { connectAsync, type MqttClient } from "mqtt";
import { afterEach, beforeEach, expect, test, vi } from "vitest";

import { dockNamed, exampleFleet } from "./example.test-data.js";
import { MqttVehicleLink } from "./mqtt-link.js";
import type { VehicleOrder, VehicleReport } from "./vehicles.js";

const topic = "vda5050/v3/Trolvanti/vehicle-2";
const settings = exampleFleet();
const start = dockNamed(settings, "machining-dock-2");
const end = dockNamed(settings, "inspection-dock-1");
const order: VehicleOrder = {
  id: "7-end",
  way: { points: [start.position, start.approach, end.approach, end.position], length: 6.5 },
  start,
  end,
};

let broker: Aedes;
let server: Server;
let client: MqttClient;
let vehicle: MqttClient;
let clock: RunClock;
let mailbox: Mailbox;
let link: MqttVehicleLink;
let received: { topic: string; message: Record<string, unknown> }[];
let reports: VehicleReport[];
let problems: string[];
let warnings: string[];

function example(name: string): Record<string, unknown> {
  const file = new URL(`../../api/vda5050/examples/${name}.json`, import.meta.url);
  return JSON.parse(readFileSync(file, "utf8")) as Record<string, unknown>;
}

beforeEach(async () => {
  broker = await Aedes.createBroker();
  server = createServer(broker.handle.bind(broker));
  server.listen(0, "127.0.0.1");
  await once(server, "listening");
  const address = `mqtt://127.0.0.1:${(server.address() as AddressInfo).port.toString()}`;
  client = await connectAsync(address);
  vehicle = await connectAsync(address);
  received = [];
  vehicle.on("message", (name, payload) => {
    const message = JSON.parse(payload.toString()) as Record<string, unknown>;
    received.push({ topic: name, message });
  });
  await vehicle.subscribeAsync([`${topic}/order`, `${topic}/instantActions`]);

  clock = new RunClock();
  clock.advanceTo(5);
  mailbox = new Mailbox();
  [reports, problems, warnings] = [[], [], []];
  link = new MqttVehicleLink({
    client,
    vehicles: new Map([["vehicle-2", "Trolvanti"]]),
    clock,
    mailbox,
    warn: (message) => warnings.push(message),
    repeatMs: 50,
    lostMs: 400,
  });
  await link.open({
    onReport: (_, report) => {
      // The work of a message holds the clock.
      expect(clock.takeWorked()).toBe(true);
      reports.push(report);
    },
    onLost: (_, problem) => problems.push(problem),
  });
});

afterEach(async () => {
  link.close();
  await client.endAsync(true);
  await vehicle.endAsync(true);
  await new Promise<void>((resolve) => {
    broker.close(resolve);
  });
  server.close();
});

function send(name: "state" | "connection", message: object): void {
  vehicle.publish(`${topic}/${name}`, JSON.stringify(message));
}

test("the vehicle gets the order again until its state shows it", async () => {
  link.drive("vehicle-2", order);
  await vi.waitFor(() => {
    expect(received.length).toBeGreaterThan(1);
  });

  send("state", example("state-drives"));
  await vi.waitFor(() => {
    expect(reports).toHaveLength(1);
  });
  const count = received.length;
  await new Promise((resolve) => setTimeout(resolve, 150));

  expect(received).toHaveLength(count);
  expect(received.map(({ message }) => message["headerId"])).toEqual(
    received.map((_, index) => index + 1),
  );
  expect(received[0]).toMatchObject({
    topic: `${topic}/order`,
    message: { orderId: "7-end", manufacturer: "Trolvanti", serialNumber: "vehicle-2" },
  });
  expect(mailbox.sent.get("vehicle-2")).toBe(count);
  expect(reports).toMatchObject([{ order: "7-end", load: "B1", isIdle: false }]);
});

test("the vehicle gets the trigger again until its state shows it", async () => {
  link.drive("vehicle-2", order);
  send("state", example("state-waits"));
  await vi.waitFor(() => {
    expect(reports).toHaveLength(1);
  });
  link.release("vehicle-2", order);
  const triggers = (): unknown[] =>
    received.filter((message) => message.topic === `${topic}/instantActions`);
  await vi.waitFor(() => {
    expect(triggers().length).toBeGreaterThan(1);
  });

  const trigger = { actionId: "7-end-trigger", actionType: "trigger", actionStatus: "FINISHED" };
  send("state", { ...example("state-idle"), orderId: "7-end", instantActionStates: [trigger] });
  await vi.waitFor(() => {
    expect(reports).toHaveLength(2);
  });
  const count = triggers().length;
  await new Promise((resolve) => setTimeout(resolve, 150));

  expect(triggers()).toHaveLength(count);
  expect(reports[1]).toMatchObject({ isIdle: true });
});

test("a vehicle that connects gets a request for its state", async () => {
  send("connection", example("connection-online"));
  await vi.waitFor(() => {
    expect(received).toMatchObject([
      { topic: `${topic}/instantActions`, message: { actions: [{ actionType: "stateRequest" }] } },
    ]);
  });
  expect(mailbox.sent.get("vehicle-2")).toBe(1);

  send("state", example("state-idle"));
  await vi.waitFor(() => {
    expect(reports).toHaveLength(1);
  });
  await new Promise((resolve) => setTimeout(resolve, 500));

  expect(received).toHaveLength(1);
  expect(problems).toEqual([]);
});

test("each state is counted, so that the clock can wait for it", async () => {
  send("state", example("state-idle"));
  send("state", example("state-idle"));

  expect(await mailbox.waitUntilReceived(new Map([["vehicle-2", 2]]))).toEqual([]);
  expect(reports).toHaveLength(2);
});

test("a vehicle that never connects is lost", async () => {
  await vi.waitFor(() => {
    expect(problems).toEqual(["The vehicle is not connected."]);
  });
});

test("a vehicle that does not answer is lost", async () => {
  send("state", example("state-idle"));
  await vi.waitFor(() => {
    expect(reports).toHaveLength(1);
  });

  link.drive("vehicle-2", order);

  await vi.waitFor(() => {
    expect(problems).toEqual(["The vehicle does not answer."]);
  });
});

test("a vehicle with a broken connection is lost, but not when it connects again", async () => {
  send("state", example("state-idle"));
  send("connection", example("connection-broken"));
  await vi.waitFor(() => {
    expect(warnings).toEqual(["The vehicle vehicle-2 has no connection."]);
  });
  send("connection", example("connection-online"));
  send("state", example("state-idle"));
  await new Promise((resolve) => setTimeout(resolve, 500));
  expect(problems).toEqual([]);

  send("connection", example("connection-broken"));

  await vi.waitFor(() => {
    expect(problems).toEqual(["The vehicle lost its connection."]);
  });
});

test("a state that is not valid gives a warning, and it is counted", async () => {
  vehicle.publish(`${topic}/state`, "{");

  expect(await mailbox.waitUntilReceived(new Map([["vehicle-2", 1]]))).toEqual([]);
  expect(warnings[0]).toContain("A state of vehicle-2 is not valid");
  expect(reports).toEqual([]);
});
