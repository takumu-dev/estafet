// The messages obey the official schemas, and mean the same as the examples that the vehicles use.
import { readFileSync } from "node:fs";

import { Ajv2020 } from "ajv/dist/2020.js";
import { expect, test } from "vitest";

import { dockNamed, exampleFleet } from "./example.test-data.js";
import type { VehicleOrder } from "./vehicles.js";
import {
  hasOrder,
  hasTrigger,
  type Header,
  orderMessage,
  reportOf,
  stateRequestMessage,
  timestampOf,
  triggerMessage,
  type VehicleState,
  vehicleState,
} from "./vda5050.js";

const folder = new URL("../../../api/vda5050/", import.meta.url);

function read(path: string): Record<string, unknown> {
  return JSON.parse(readFileSync(new URL(path, folder), "utf8")) as Record<string, unknown>;
}

function example(name: string): VehicleState {
  return vehicleState.parse(read(`examples/state-${name}.json`));
}

function check(schema: string, message: object): void {
  // The schemas of the standard have words that only people use.
  const ajv = new Ajv2020({ strict: false, validateFormats: false, validateSchema: false });
  // Ajv does not have the older version of JSON Schema that the standard names.
  const definition = read(`schemas/${schema}.schema`);
  delete definition["$schema"];
  const validate = ajv.compile(definition);
  // Only the text of the message goes to the vehicle.
  validate(JSON.parse(JSON.stringify(message)));
  expect(validate.errors).toBeNull();
}

const settings = exampleFleet();
const start = dockNamed(settings, "machining-dock-2");
const end = dockNamed(settings, "inspection-dock-1");
const order: VehicleOrder = {
  id: "7-end",
  way: { points: [start.position, start.approach, end.approach, end.position], length: 6.5 },
  start,
  end,
};
const header: Header = {
  headerId: 4,
  timestamp: timestampOf(5),
  version: "3.0.1",
  manufacturer: "Trolvanti",
  serialNumber: "vehicle-2",
};

test("an order has the same form as the example", () => {
  const message = orderMessage(header, order) as { nodes: object[]; edges: object[] };
  const expected = read("examples/order.json") as { nodes: object[]; edges: object[] };

  check("order", message);
  expect(message).toMatchObject({ orderId: "7-end", timestamp: "1970-01-01T00:00:05.000Z" });
  for (const [index, node] of expected.nodes.entries()) {
    const { sequenceId, released, actions, nodePosition } = node as {
      sequenceId: number;
      released: boolean;
      actions: object[];
      nodePosition: { x: number; y: number };
    };
    expect(message.nodes[index]).toMatchObject({
      ...{ sequenceId, released, actions },
      nodePosition: {
        x: expect.closeTo(nodePosition.x, 1) as number,
        y: expect.closeTo(nodePosition.y, 1) as number,
      },
    });
  }
  expect(message.nodes.at(0)).toMatchObject({ nodeId: "machining-dock-2" });
  expect(message.nodes.at(-1)).toMatchObject({ nodeId: "inspection-dock-1" });
  expect(message.edges).toMatchObject([
    { sequenceId: 1, orientation: Math.PI },
    { sequenceId: 3, orientation: 0 },
    { sequenceId: 5, orientation: 0 },
  ]);
});

test("an order for the dock where the vehicle stands has only the wait", () => {
  const message = orderMessage(header, {
    id: "7-start",
    way: { points: [start.position], length: 0 },
    start,
    end: start,
  });

  check("order", message);
  expect(message).toMatchObject({
    nodes: [{ nodeId: "machining-dock-2", actions: [{ actionId: "7-start-wait" }] }],
    edges: [],
  });
});

test("the trigger is the same as the example", () => {
  const message = triggerMessage(header, order);

  check("instantActions", message);
  expect(message).toMatchObject({ actions: read("examples/trigger.json")["actions"] as object[] });
});

test("the request for a state obeys the schema", () => {
  const message = stateRequestMessage(header);

  check("instantActions", message);
  expect(message).toMatchObject({ actions: read("examples/state-request.json")["actions"] as [] });
});

test("a vehicle that drives has the last point where it was", () => {
  const state = example("drives");

  expect(reportOf(state, order)).toEqual({
    order: "7-end",
    lastPoint: state.lastNodeSequenceId / 2,
    waits: false,
    isIdle: false,
    load: "B1",
    problem: undefined,
  });
});

test("a vehicle at the end of its order waits for the trigger", () => {
  expect(reportOf(example("waits"), order)).toMatchObject({
    lastPoint: 3,
    waits: true,
    isIdle: false,
    load: "B1",
  });
});

test("a vehicle without work is idle", () => {
  expect(reportOf(example("idle"), undefined)).toMatchObject({ waits: false, isIdle: true });
});

test("an order that the vehicle refuses is a problem, and the vehicle has it", () => {
  const state = example("refuses");

  expect(hasOrder(state, order)).toBe(true);
  expect(reportOf(state, order).problem).toBe("The vehicle is not at the first node.");
  expect(reportOf(state, { ...order, id: "8-start" }).problem).toBeUndefined();
});

test.each([
  ["WARNING", undefined],
  ["URGENT", undefined],
  ["CRITICAL", "The wheel is lost."],
  ["FATAL", "The wheel is lost."],
] as const)("an error with the level %s gives the problem %s", (errorLevel, problem) => {
  const error = {
    errorType: "WHEEL",
    errorLevel,
    errorDescription: "The wheel is lost.",
    errorReferences: [],
  };

  expect(reportOf({ ...example("waits"), errors: [error] }, order).problem).toBe(problem);
});

test("the state shows if the vehicle got the order and the trigger", () => {
  const state = example("waits");
  const triggered: VehicleState = {
    ...state,
    instantActionStates: [{ actionId: "7-end-trigger", actionStatus: "FINISHED" }],
  };

  expect(hasOrder(state, order)).toBe(true);
  expect(hasOrder(state, { ...order, id: "8-start" })).toBe(false);
  expect(hasTrigger(state, order)).toBe(false);
  expect(hasTrigger(triggered, order)).toBe(true);
});
