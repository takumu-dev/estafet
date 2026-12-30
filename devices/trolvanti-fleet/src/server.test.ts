// The fleet manager obeys api/fleet/openapi.yaml and the rules that are the same for all devices.
import { readFileSync } from "node:fs";
import type { AddressInfo } from "node:net";

import { RunClock } from "@estafet/common/clock";
import { Ajv2020 } from "ajv/dist/2020.js";
import type { FastifyInstance } from "fastify";
import { afterEach, beforeEach, expect, test } from "vitest";
import { parse } from "yaml";

import { ALIVE_MS, EventStream } from "./event-stream.js";
import { exampleFleet } from "./example.test-data.js";
import { Fleet } from "./fleet.js";
import { ManualTimer } from "./manual-timer.test-data.js";
import { MovingVehicles } from "./moving-vehicles.test-data.js";
import { createServer, toMessage } from "./server.js";

const definition: unknown = parse(
  readFileSync(new URL("../../../api/fleet/openapi.yaml", import.meta.url), "utf8"),
);
const ajv = new Ajv2020({ strict: false }).addSchema(definition as object, "api");

interface Answer {
  readonly status: number;
  readonly body: Record<string, unknown>;
}

const settings = exampleFleet();
let clock: RunClock;
let vehicles: MovingVehicles;
let events: EventStream;
let timer: ManualTimer;
let fleet: Fleet;
let server: FastifyInstance;

beforeEach(() => {
  clock = new RunClock();
  clock.advanceTo(5);
  vehicles = new MovingVehicles(clock, settings.vehicles, 1);
  timer = new ManualTimer();
  events = new EventStream(timer);
  fleet = new Fleet(clock, vehicles, settings, (transport) => {
    events.send(transport.order, transport.state, toMessage(transport));
  });
  vehicles.listener = fleet;
  vehicles.report("vehicle-1");
  vehicles.report("vehicle-2");
  server = createServer(fleet, events);
});

afterEach(async () => {
  events.close();
  await server.close();
});

/** Checks that the definition permits a value. */
function check(schema: string, value: unknown): void {
  const validate = ajv.getSchema(`api#/${schema}`);
  if (validate === undefined) {
    throw new Error(`The definition has no ${schema}.`);
  }
  expect(validate(value), JSON.stringify(validate.errors)).toBe(true);
}

/** Sends a request, and checks that the definition has the answer. */
async function send(method: "GET" | "POST", url: string, body?: object): Promise<Answer> {
  const response = await server.inject({ method, url, ...(body && { payload: body }) });
  const path = url.replace(/\/transports\/[^/]+/u, "/transports/{order}");
  const status = response.statusCode;
  const operations = (
    definition as { paths: Record<string, Record<string, { responses: object }>> }
  ).paths[path];
  expect(operations?.[method.toLowerCase()]?.responses).toHaveProperty([status.toString()]);
  const content = response.json<Record<string, unknown>>();
  check(`components/schemas/${status < 300 ? "Transport" : "Refusal"}`, content);
  return { status, body: content };
}

const order7 = { order: 7, part: "B1", start_area: "machining", end_area: "inspection" };

/** Moves the vehicles until a transport has a state. */
async function advanceUntil(state: string): Promise<void> {
  for (let step = 0; (await send("GET", "/transports/7")).body["state"] !== state; step += 1) {
    if (step > 200) {
      throw new Error(`The transport never has the state ${state}.`);
    }
    vehicles.advance(0.5);
  }
}

test("a transport goes through all its states", async () => {
  const first = await send("POST", "/transports", order7);
  expect(first).toMatchObject({
    status: 201,
    body: { ...order7, state: "to_start", vehicle: "vehicle-1", accepted_at: 5 },
  });
  await advanceUntil("at_start");
  vehicles.vehicle("vehicle-1").load = "B1";
  expect(await send("POST", "/transports/7/loaded")).toMatchObject({
    status: 202,
    body: { state: "loaded" },
  });
  await advanceUntil("to_end");
  expect((await send("POST", "/transports/7/loaded")).status).toBe(200);
  await advanceUntil("at_end");
  delete vehicles.vehicle("vehicle-1").load;
  expect(await send("POST", "/transports/7/unloaded")).toMatchObject({
    status: 202,
    body: { state: "unloaded" },
  });
  await advanceUntil("completed");

  expect((await send("GET", "/transports/7")).body).toMatchObject({ changed_at: clock.now });
});

test("a transport ends at its start when the scheduler does not need it any more", async () => {
  await send("POST", "/transports", order7);
  await advanceUntil("at_start");

  expect(await send("POST", "/transports/7/unloaded")).toMatchObject({
    status: 202,
    body: { state: "unloaded" },
  });
  await advanceUntil("completed");
  expect((await send("POST", "/transports/7/unloaded")).status).toBe(200);
});

test("a transport that waits for a vehicle has no vehicle", async () => {
  for (const order of [5, 6, 7]) {
    await send("POST", "/transports", { ...order7, order });
  }

  expect((await send("GET", "/transports/7")).body).toEqual({
    ...order7,
    state: "accepted",
    accepted_at: 5,
    changed_at: 5,
  });
});

test("a failed transport has the reason", async () => {
  await send("POST", "/transports", order7);
  vehicles.report("vehicle-1", { problem: "A wheel is lost." });

  expect((await send("GET", "/transports/7")).body).toMatchObject({
    state: "failed",
    failure: "A wheel is lost.",
    changed_at: 5,
  });
});

test("the same order number does not start a second transport", async () => {
  await send("POST", "/transports", order7);

  expect((await send("POST", "/transports", order7)).status).toBe(200);
  expect(vehicles.orders).toHaveLength(1);
});

test.each([
  [{ ...order7, end_area: "moon" }, "unknown_area"],
  [{ ...order7, end_area: "machining" }, "same_area"],
])(
  "a transport that is not possible is refused, and its number stays free",
  async (body, reason) => {
    expect(await send("POST", "/transports", body)).toMatchObject({
      status: 409,
      body: { reason },
    });

    expect((await send("GET", "/transports/7")).status).toBe(404);
  },
);

test("a message about the tray in the wrong state is refused", async () => {
  await send("POST", "/transports", order7);

  expect(await send("POST", "/transports/7/unloaded")).toMatchObject({
    status: 409,
    body: { reason: "wrong_state" },
  });
  expect(await send("POST", "/transports/9/loaded")).toMatchObject({
    status: 404,
    body: { reason: "unknown_order" },
  });
});

test.each([
  { ...order7, order: 0 },
  { ...order7, order: 2_147_483_648 },
  { ...order7, order: "7" },
  { ...order7, part: "" },
  { ...order7, speed: 2 },
  { order: 7, part: "B1" },
])("the fleet manager refuses the request %j", async (body) => {
  expect(await send("POST", "/transports", body)).toMatchObject({
    status: 400,
    body: { reason: "not_valid" },
  });
});

test("a body that is not JSON and a wrong number are not valid", async () => {
  const response = await server.inject({
    method: "POST",
    url: "/transports",
    headers: { "content-type": "application/json" },
    payload: "{",
  });
  expect([response.statusCode, response.json()]).toEqual([
    400,
    { reason: "not_valid", message: "The body is not JSON." },
  ]);
  expect((await send("GET", "/transports/seven")).status).toBe(400);
});

test("the fleet manager is not available for new transports when it stops", async () => {
  await fleet.stop(Promise.resolve());

  expect(await send("POST", "/transports", order7)).toMatchObject({
    status: 503,
    body: { reason: "unavailable" },
  });
});

test("a client gets each change as an event, and the events are counted", async () => {
  await server.listen({ host: "127.0.0.1", port: 0 });
  const { port } = server.server.address() as AddressInfo;
  await send("POST", "/transports", { ...order7, order: 5 });
  // Nobody got the events before the connection, so nobody waits for them.
  expect(events.takeNewReports()).toEqual([]);

  const response = await fetch(`http://127.0.0.1:${port.toString()}/events`);
  await send("POST", "/transports", order7);
  await advanceUntil("at_start");
  const counts = events.takeNewReports();
  events.close();
  const text = await response.text();

  expect(response.headers.get("content-type")).toBe("text/event-stream");
  const received = [...text.matchAll(/event: (.*)\ndata: (.*)\n\n/gu)].map(([, name, data]) => ({
    name,
    data: JSON.parse(data ?? "") as Record<string, unknown>,
  }));
  for (const { data } of received) {
    check("components/schemas/Transport", data);
  }
  const ofOrder7 = received.filter(({ data }) => data["order"] === 7);
  expect([...new Set(ofOrder7.map(({ name }) => name))]).toEqual([
    "accepted",
    "to_start",
    "at_start",
  ]);
  expect(ofOrder7.every(({ name, data }) => name === data["state"])).toBe(true);
  expect(counts.find(({ order }) => order === 7)?.count).toBe(ofOrder7.length);
  expect(events.takeNewReports()).toEqual([]);
});

test("a failed transport has the expected arrival of a vehicle that stopped on its way", async () => {
  await send("POST", "/transports", order7);
  await send("POST", "/transports", { ...order7, order: 8 });

  fleet.onLost("vehicle-2", "The vehicle vehicle-2 lost its connection.");

  const { body } = await send("GET", "/transports/8");
  expect(body).toMatchObject({ state: "failed", vehicle: "vehicle-2" });
  expect(body["expected_arrival"]).toBeGreaterThan(5);
});

test("a client gets signs of life, which are not counted", async () => {
  await server.listen({ host: "127.0.0.1", port: 0 });
  const { port } = server.server.address() as AddressInfo;
  const response = await fetch(`http://127.0.0.1:${port.toString()}/events`);

  timer.advance(3 * ALIVE_MS);

  expect(events.takeNewReports()).toEqual([]);
  events.close();
  expect(await response.text()).toBe(`: connected\n\n${"event: alive\ndata: {}\n\n".repeat(3)}`);
});

test.each([
  ["NewTransport", "new-transport"],
  ["Transport", "accepted"],
  ["Transport", "to-start"],
  ["Transport", "at-start"],
  ["Transport", "loaded"],
  ["Transport", "to-end"],
  ["Transport", "at-end"],
  ["Transport", "completed"],
  ["Transport", "failed"],
  ["Refusal", "refusal"],
])("the definition of %s permits the example %s, which other programs use", (schema, example) => {
  const file = new URL(`../../../api/fleet/examples/${example}.json`, import.meta.url);

  check(`components/schemas/${schema}`, JSON.parse(readFileSync(file, "utf8")));
});
