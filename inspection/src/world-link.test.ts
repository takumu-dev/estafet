import { Code, ConnectError, createRouterTransport } from "@connectrpc/connect";
import { expect, test } from "vitest";

import { Clock } from "./generated/clock/clock_pb.js";
import { WorldLink } from "./generated/world/world_pb.js";
import { RunClock } from "./run-clock.js";
import { followClock, WorldPartPlace } from "./world-link.js";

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
  const machines: string[] = [];
  const transport = createRouterTransport(({ service }) => {
    service(WorldLink, {
      startProcess: ({ machine }) => {
        machines.push(machine);
        return { extraSeconds: 12.5, rejected: machines.length > 1 };
      },
    });
  });
  const place = new WorldPartPlace(transport, "inspection-1");

  expect(await place.startStep()).toEqual({
    kind: "step",
    extraSeconds: 12.5,
    result: "accepted",
  });
  expect(await place.startStep()).toMatchObject({ result: "rejected" });
  expect(machines).toEqual(["inspection-1", "inspection-1"]);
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

test("the clock follows the time of the run until the program stops", async () => {
  const clock = new RunClock();
  // This clock needs no confirmation, so the work does not stop it.
  clock.hold();
  const stop = new AbortController();
  const transport = createRouterTransport(({ service }) => {
    service(Clock, {
      async *follow(_, { signal }) {
        yield { time: 1 };
        yield { time: 2.5 };
        await new Promise((resolve) => {
          signal.addEventListener("abort", resolve);
        });
      },
    });
  });
  const warnings: string[] = [];
  const following = followClock(transport, "inspection-1", clock, stop.signal, (message) => {
    warnings.push(message);
  });

  await clock.waitUntil(2.5);
  stop.abort();
  await following;

  expect(clock.now).toBe(2.5);
  expect(warnings).toEqual([]);
});

test("the machine confirms a time when its work ended", async () => {
  const clock = new RunClock();
  const hold = clock.hold();
  const stop = new AbortController();
  const contents: unknown[] = [];
  const allConfirmed = new Promise<void>((resolve) => {
    const transport = createRouterTransport(({ service }) => {
      service(Clock, {
        async *follow(requests, { signal }) {
          const messages = requests[Symbol.asyncIterator]();
          const read = async (): Promise<void> => {
            const next = await messages.next();
            contents.push(next.done === true ? undefined : next.value.content);
          };
          await read();
          for (const time of [1, 1.5]) {
            yield { time, mustConfirm: true };
            await read();
          }
          resolve();
          await new Promise((end) => {
            signal.addEventListener("abort", end);
          });
        },
      });
    });
    void followClock(transport, "inspection-1", clock, stop.signal, () => undefined);
  });
  await clock.waitUntil(1);
  await new Promise(setImmediate);
  expect(contents).toHaveLength(1);

  hold.release();
  await allConfirmed;
  stop.abort();

  expect(contents).toMatchObject([
    { case: "join", value: { program: "inspection-1" } },
    { case: "confirmation", value: { worked: true } },
    { case: "confirmation", value: { worked: false } },
  ]);
});
