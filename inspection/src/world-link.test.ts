import { Code, ConnectError, createRouterTransport } from "@connectrpc/connect";
import { expect, test } from "vitest";

import { WorldLink } from "./generated/world/world_pb.js";
import { WorldPartPlace } from "./world-link.js";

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
