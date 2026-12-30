// The machine obeys api/inspection/openapi.yaml and the rules that are the same for all devices.
import { readFileSync } from "node:fs";

import { RunClock } from "@estafet/common/clock";
import { Ajv2020 } from "ajv/dist/2020.js";
import type { FastifyInstance } from "fastify";
import { beforeEach, expect, test } from "vitest";
import { parse } from "yaml";

import {
  type Delay,
  Inspections,
  type PartInPlace,
  type PlannedStep,
  type Unavailable,
} from "./inspections.js";
import { createServer } from "./server.js";

const definition: unknown = parse(
  readFileSync(new URL("../../../api/inspection/openapi.yaml", import.meta.url), "utf8"),
);
const ajv = new Ajv2020({ strict: false }).addSchema(definition as object, "api");

interface Answer {
  readonly status: number;
  readonly body: Record<string, unknown>;
}

let clock: RunClock;
let inPlace: PartInPlace | Unavailable;
let step: PlannedStep | Unavailable;
let delays: (Delay | Unavailable)[];
let looks: number;
let started: number[];
let states: string[];
let inspections: Inspections;
let server: FastifyInstance;

beforeEach(() => {
  clock = new RunClock();
  clock.advanceTo(100);
  inPlace = { kind: "part", name: "B1" };
  step = { kind: "step", extraSeconds: 0, result: "accepted" };
  delays = [];
  looks = 0;
  started = [];
  const place = {
    readPart: (): Promise<PartInPlace | Unavailable> => {
      looks += 1;
      return Promise.resolve(inPlace);
    },
    startStep: (order: number): Promise<PlannedStep | Unavailable> => {
      started.push(order);
      return Promise.resolve(step);
    },
    readDelay: (): Promise<Delay | Unavailable> =>
      Promise.resolve(delays.shift() ?? { kind: "delay", seconds: 0 }),
  };
  states = [];
  inspections = new Inspections(clock, place, new Map([[1, 20]]), ({ state }) => {
    states.push(state);
  });
  server = createServer(inspections);
});

/** Sends a request, and checks that the definition has the answer. */
async function send(method: "GET" | "POST", url: string, body?: object): Promise<Answer> {
  const response = await server.inject({ method, url, ...(body && { payload: body }) });
  const path = method === "POST" ? "~1inspections" : "~1inspections~1%7Border%7D";
  const status = response.statusCode;
  const schema = `api#/paths/${path}/${method.toLowerCase()}/responses/${status.toString()}/content/application~1json/schema`;
  const validate = ajv.getSchema(schema);
  if (validate === undefined) {
    throw new Error(`The definition has no answer ${status.toString()} for ${method} ${url}.`);
  }
  const content = response.json<Record<string, unknown>>();
  expect(validate(content), JSON.stringify(validate.errors)).toBe(true);
  return { status, body: content };
}

const order7 = { order: 7, part: "B1", program: 1 };

/** Lets the work that waits for the clock continue. */
async function moveClockTo(time: number): Promise<void> {
  clock.advanceTo(time);
  await new Promise(setImmediate);
}

test("an order goes from accepted to running and done, with times on the clock of the run", async () => {
  expect(await send("POST", "/inspections", order7)).toEqual({
    status: 201,
    body: { ...order7, state: "accepted", accepted_at: 100 },
  });
  expect(started).toEqual([7]);

  await moveClockTo(119.9);
  expect((await send("GET", "/inspections/7")).body).toEqual({
    ...order7,
    state: "running",
    accepted_at: 100,
  });

  await moveClockTo(120);
  expect((await send("GET", "/inspections/7")).body).toEqual({
    ...order7,
    state: "done",
    result: "accepted",
    accepted_at: 100,
    ended_at: 120,
  });
});

test("each new state of an order is known at once", async () => {
  await send("POST", "/inspections", order7);
  expect(states).toEqual(["running"]);

  await moveClockTo(120);
  expect(states).toEqual(["running", "done"]);
});

test("a problem during the work makes the order longer", async () => {
  await send("POST", "/inspections", order7);
  delays = [
    { kind: "delay", seconds: 180 },
    { kind: "delay", seconds: 5 },
  ];

  await moveClockTo(120);
  await moveClockTo(300);
  await moveClockTo(304.9);
  expect((await send("GET", "/inspections/7")).body).toMatchObject({ state: "running" });
  await moveClockTo(305);

  expect((await send("GET", "/inspections/7")).body).toMatchObject({
    state: "done",
    ended_at: 305,
  });
});

test("an order fails when nobody knows if it can end", async () => {
  await send("POST", "/inspections", order7);
  delays = [{ kind: "unavailable", message: "The world is away." }];

  await moveClockTo(120);

  expect((await send("GET", "/inspections/7")).body).toMatchObject({
    state: "failed",
    failure: "The world is away.",
  });
});

test("a step that is late ends after its extra time", async () => {
  step = { kind: "step", extraSeconds: 300, result: "accepted" };
  await send("POST", "/inspections", order7);

  await moveClockTo(419.9);
  expect((await send("GET", "/inspections/7")).body).toMatchObject({ state: "running" });

  await moveClockTo(420);
  expect((await send("GET", "/inspections/7")).body).toMatchObject({
    state: "done",
    ended_at: 420,
  });
});

test("a part that is not good is rejected", async () => {
  step = { kind: "step", extraSeconds: 0, result: "rejected" };
  await send("POST", "/inspections", order7);

  await moveClockTo(120);

  expect((await send("GET", "/inspections/7")).body).toMatchObject({
    state: "done",
    result: "rejected",
  });
});

test("an inspection holds the clock only while it has work", async () => {
  await send("POST", "/inspections", order7);
  await clock.waitUntilIdle();
  clock.takeWorked();

  clock.advanceTo(120);
  await clock.waitUntilIdle();

  expect(clock.takeWorked()).toBe(true);
  expect(inspections.get(7)).toMatchObject({ state: "done", endedAt: 120 });
});

test("an order is refused when the step cannot start, and its number stays free", async () => {
  step = { kind: "unavailable", message: "The world is away." };

  expect(await send("POST", "/inspections", order7)).toEqual({
    status: 503,
    body: { reason: "unavailable", message: "The world is away." },
  });
  expect((await send("GET", "/inspections/7")).status).toBe(404);
});

test("the same order number does not start the work again", async () => {
  await send("POST", "/inspections", order7);
  await moveClockTo(120);
  await moveClockTo(130);

  const second = await send("POST", "/inspections", order7);

  expect(second.status).toBe(200);
  expect(second.body).toMatchObject({ state: "done", accepted_at: 100, ended_at: 120 });
  expect(looks).toBe(1);
});

test("two requests with the same number at the same time start one inspection", async () => {
  const answers = await Promise.all([
    send("POST", "/inspections", order7),
    send("POST", "/inspections", order7),
  ]);

  expect(answers.map(({ status }) => status)).toEqual([201, 200]);
  expect(looks).toBe(1);
});

test("the machine refuses a second order while it is busy, and takes it later", async () => {
  await send("POST", "/inspections", order7);

  expect(await send("POST", "/inspections", { ...order7, order: 8 })).toEqual({
    status: 409,
    body: { reason: "busy", message: "The machine is busy with the order 7." },
  });
  expect((await send("GET", "/inspections/8")).status).toBe(404);

  await moveClockTo(120);
  expect((await send("POST", "/inspections", { ...order7, order: 8 })).status).toBe(201);
});

test.each<[string, PartInPlace]>([
  ["no part", { kind: "empty" }],
  ["a different part", { kind: "part", name: "A1" }],
])("the machine refuses a start with %s in the machine", async (_, content) => {
  inPlace = content;

  expect(await send("POST", "/inspections", order7)).toEqual({
    status: 409,
    body: { reason: "no_part", message: "The part B1 is not in the machine." },
  });
});

test("the machine refuses an unknown program", async () => {
  expect(await send("POST", "/inspections", { ...order7, program: 9 })).toEqual({
    status: 409,
    body: { reason: "unknown_program", message: "The program 9 is unknown." },
  });
});

test("the machine says when it cannot look for the part", async () => {
  inPlace = { kind: "unavailable", message: "The world program did not answer." };

  expect(await send("POST", "/inspections", order7)).toEqual({
    status: 503,
    body: { reason: "unavailable", message: "The world program did not answer." },
  });
});

test.each([
  { ...order7, order: 0 },
  { ...order7, order: 2_147_483_648 },
  { ...order7, order: 1.5 },
  { ...order7, order: "7" },
  { ...order7, part: "" },
  { ...order7, speed: 2 },
  { order: 7, part: "B1" },
])("the machine refuses the request %j", async (body) => {
  const answer = await send("POST", "/inspections", body);

  expect(answer.status).toBe(400);
  expect(answer.body["reason"]).toBe("not_valid");
});

test("a body that is not JSON is not valid", async () => {
  const response = await server.inject({
    method: "POST",
    url: "/inspections",
    headers: { "content-type": "application/json" },
    payload: "{",
  });

  expect(response.statusCode).toBe(400);
  expect(response.json()).toEqual({ reason: "not_valid", message: "The body is not JSON." });
});

test("unknown orders are not found, and wrong numbers are not valid", async () => {
  expect(await send("GET", "/inspections/7")).toEqual({
    status: 404,
    body: { reason: "unknown_order", message: "The order 7 is unknown." },
  });
  expect((await send("GET", "/inspections/seven")).status).toBe(400);
});

test("the active order ends before the program stops", async () => {
  await send("POST", "/inspections", order7);

  const never = (): Promise<never> => new Promise(() => undefined);
  const stopping = inspections.stop({ order: never, lastState: never });
  expect((await send("POST", "/inspections", { ...order7, order: 8 })).status).toBe(503);
  await moveClockTo(120);

  // The program answers this question before it stops.
  expect((await send("GET", "/inspections/7")).body["state"]).toBe("done");
  await stopping;
});

test("an order that does not end is failed when the program stops", async () => {
  await send("POST", "/inspections", order7);
  await moveClockTo(105);

  const atOnce = (): Promise<void> => Promise.resolve();
  await inspections.stop({ order: atOnce, lastState: atOnce });

  expect((await send("GET", "/inspections/7")).body).toEqual({
    ...order7,
    state: "failed",
    failure: "The inspection program stopped.",
    accepted_at: 100,
    ended_at: 105,
  });
  // The time of the program ends, but the failed order does not change again.
  await moveClockTo(130);
  expect((await send("GET", "/inspections/7")).body["state"]).toBe("failed");
});

test.each([
  ["NewInspection", "new-inspection"],
  ["Inspection", "accepted"],
  ["Inspection", "running"],
  ["Inspection", "done"],
  ["Inspection", "failed"],
  ["Refusal", "refusal"],
])("the definition of %s permits the example %s, which other programs use", (schema, example) => {
  const file = new URL(`../../../api/inspection/examples/${example}.json`, import.meta.url);
  const validate = ajv.getSchema(`api#/components/schemas/${schema}`);

  expect(validate?.(JSON.parse(readFileSync(file, "utf8"))), JSON.stringify(validate?.errors)).toBe(
    true,
  );
});
