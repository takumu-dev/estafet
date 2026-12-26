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
  const stop = new AbortController();
  const transport = createRouterTransport(({ service }) => {
    service(Clock, {
      async *watch(_, { signal }) {
        yield { time: 1 };
        yield { time: 2.5 };
        await new Promise((resolve) => {
          signal.addEventListener("abort", resolve);
        });
      },
    });
  });
  const warnings: string[] = [];
  const following = followClock(transport, clock, stop.signal, (message) => {
    warnings.push(message);
  });

  await clock.waitUntil(2.5);
  stop.abort();
  await following;

  expect(clock.now).toBe(2.5);
  expect(warnings).toEqual([]);
});
