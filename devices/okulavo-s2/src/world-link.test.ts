import { Code, ConnectError, createRouterTransport } from "@connectrpc/connect";
import { expect, test, vi } from "vitest";

import { MachineState, WorldLink } from "./generated/world/world_pb.js";
import type { Inspection } from "./inspections.js";
import { WorldPartPlace, WorldStateDisplay } from "./world-link.js";

test.each([
  ["B1", { kind: "part", name: "B1" }],
  ["", { kind: "empty" }],
])("the part %j in the place of the machine is read", async (part, expected) => {
  const places: string[] = [];
  const transport = createRouterTransport(({ service }) => {
    service(WorldLink, {
      getPlace: ({ place }) => {
        places.push(place);
        return { part };
      },
    });
  });

  expect(await new WorldPartPlace(transport, "inspection-1").readPart()).toEqual(expected);
  expect(places).toEqual(["inspection-1"]);
});

test("the planned problems of a step are read", async () => {
  const requests: unknown[] = [];
  const transport = createRouterTransport(({ service }) => {
    service(WorldLink, {
      startProcess: ({ machine, order }) => {
        requests.push([machine, order]);
        return { extraSeconds: 12.5, rejected: requests.length > 1 };
      },
    });
  });
  const place = new WorldPartPlace(transport, "inspection-1");

  expect(await place.startStep(7)).toEqual({
    kind: "step",
    extraSeconds: 12.5,
    result: "accepted",
  });
  expect(await place.startStep(8)).toMatchObject({ result: "rejected" });
  expect(requests).toEqual([
    ["inspection-1", 7],
    ["inspection-1", 8],
  ]);
});

test("the world says how much longer the work takes", async () => {
  const devices: string[] = [];
  const transport = createRouterTransport(({ service }) => {
    service(WorldLink, {
      getDelay: ({ device }) => {
        devices.push(device);
        return { seconds: 180 };
      },
    });
  });

  expect(await new WorldPartPlace(transport, "inspection-1").readDelay()).toEqual({
    kind: "delay",
    seconds: 180,
  });
  expect(devices).toEqual(["inspection-1"]);
});

test("a world program that does not answer gives the reason", async () => {
  const transport = createRouterTransport(({ service }) => {
    service(WorldLink, {
      getPlace: () => {
        throw new ConnectError("away", Code.Unavailable);
      },
    });
  });

  expect(await new WorldPartPlace(transport, "inspection-1").readPart()).toEqual({
    kind: "unavailable",
    message: "The world program did not answer: [unavailable] away",
  });
});

test("the machine does not wait forever for the world program", async () => {
  const transport = createRouterTransport(({ service }) => {
    service(WorldLink, { getPlace: () => new Promise(() => undefined) });
  });

  const found = await new WorldPartPlace(transport, "inspection-1", 20).readPart();

  expect(found.kind).toBe("unavailable");
});

const order7 = { order: 7, part: "B1", program: 1, acceptedAt: 5 };
const running: Inspection = { ...order7, state: "running" };
const done: Inspection = { ...order7, state: "done", result: "rejected", endedAt: 25 };
const failed: Inspection = { ...order7, state: "failed", failure: "stopped", endedAt: 25 };

test("the machine shows that it waits, works and has an error", async () => {
  const states: unknown[] = [];
  const transport = createRouterTransport(({ service }) => {
    service(WorldLink, {
      showMachineState: async (requests) => {
        for await (const { machine, state } of requests) {
          states.push([machine, state]);
        }
        return {};
      },
    });
  });
  const display = new WorldStateDisplay(transport, "inspection-1");
  const stop = new AbortController();
  const ended = display.run(stop.signal, () => undefined);

  // A part that is not good is no error of the machine.
  for (const inspection of [running, done, failed]) {
    display.show(inspection);
  }

  await vi.waitFor(() => {
    expect(states).toEqual([
      ["inspection-1", MachineState.WAITS],
      ["inspection-1", MachineState.WORKS],
      ["inspection-1", MachineState.WAITS],
      ["inspection-1", MachineState.ERROR],
    ]);
  });
  stop.abort();
  await ended;
});

test("the machine shows its last state again after a lost connection", async () => {
  const states: MachineState[] = [];
  const warnings: string[] = [];
  const transport = createRouterTransport(({ service }) => {
    service(WorldLink, {
      showMachineState: async (requests) => {
        for await (const { state } of requests) {
          states.push(state);
          if (states.length === 1) {
            throw new ConnectError("away", Code.Unavailable);
          }
        }
        return {};
      },
    });
  });
  const display = new WorldStateDisplay(transport, "inspection-1");
  const stop = new AbortController();
  const ended = display.run(stop.signal, (message) => {
    warnings.push(message);
    // The state changes while there is no connection.
    display.show(running);
  });

  await vi.waitFor(
    () => {
      expect(states).toEqual([MachineState.WAITS, MachineState.WORKS]);
    },
    { timeout: 5000 },
  );
  expect(warnings).toEqual(["The machine cannot show its state: [unavailable] away"]);
  stop.abort();
  await ended;
});

test("the machine shows the same state again and again", async () => {
  const states: MachineState[] = [];
  const transport = createRouterTransport(({ service }) => {
    service(WorldLink, {
      showMachineState: async (requests) => {
        for await (const { state } of requests) {
          states.push(state);
        }
        return {};
      },
    });
  });
  const stop = new AbortController();
  const ended = new WorldStateDisplay(transport, "inspection-1", 10).run(
    stop.signal,
    () => undefined,
  );

  await vi.waitFor(() => {
    expect(states.length).toBeGreaterThan(2);
  });
  expect(new Set(states)).toEqual(new Set([MachineState.WAITS]));
  stop.abort();
  await ended;
});
