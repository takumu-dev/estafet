import { Code, ConnectError, createRouterTransport } from "@connectrpc/connect";
import { expect, test } from "vitest";

import { CalculatedMoves, StorageHardware, WorldLink } from "./generated/world/world_pb.js";
import { WorldAxes, WorldPlaces } from "./world-link.js";

const position = { along: 0.1, height: 0.5, reach: -0.2 };

test("the parts in the places are read", async () => {
  const transport = createRouterTransport(({ service }) => {
    service(WorldLink, {
      getPlace: ({ place }) => ({ part: place === "storage-1-1" ? "B1" : "" }),
    });
  });
  const places = new WorldPlaces(transport);

  expect(await places.readPart("storage-1-1")).toEqual({ kind: "part", name: "B1" });
  expect(await places.readPart("storage-1-2")).toEqual({ kind: "empty" });
});

test("a part goes into a place of the calculated world", async () => {
  const puts: unknown[] = [];
  const transport = createRouterTransport(({ service }) => {
    service(CalculatedMoves, {
      putPart: ({ part, place }) => {
        puts.push([part, place]);
        if (puts.length > 1) {
          throw new ConnectError("The place is full.", Code.FailedPrecondition);
        }
        return {};
      },
    });
  });
  const places = new WorldPlaces(transport);

  expect(await places.putPart("B1", "storage-1-1")).toBeUndefined();
  expect(await places.putPart("B2", "storage-1-1")).toMatchObject({ kind: "unavailable" });
  expect(puts).toEqual([
    ["B1", "storage-1-1"],
    ["B2", "storage-1-1"],
  ]);
});

test("the axes of this robot move to the target and give their real positions", async () => {
  const requests: unknown[] = [];
  const transport = createRouterTransport(({ service }) => {
    service(StorageHardware, {
      getAxes: ({ robot }) => {
        requests.push(robot);
        return { positions: position };
      },
      moveAxes: ({ robot, target, duration }) => {
        requests.push([robot, target?.along, target?.height, target?.reach, duration]);
        return { positions: { ...position, along: 0.11 } };
      },
    });
  });
  const axes = new WorldAxes(transport, "storage-robot-1");

  expect(await axes.read()).toMatchObject(position);
  expect(await axes.move(position, 1.5)).toMatchObject({ ...position, along: 0.11 });
  expect(requests).toEqual(["storage-robot-1", ["storage-robot-1", 0.1, 0.5, -0.2, 1.5]]);
});

test("the time limit of a movement is a whole number of milliseconds", async () => {
  const limits: (string | null)[] = [];
  const transport = createRouterTransport(({ service }) => {
    service(StorageHardware, {
      moveAxes: (_, { requestHeader }) => {
        limits.push(requestHeader.get("connect-timeout-ms"));
        return { positions: position };
      },
    });
  });

  await new WorldAxes(transport, "storage-robot-1").move(position, 1.23456789);

  // The gRPC protocol permits no decimal point here.
  expect(limits).toEqual(["13704"]);
});

test("a world program that does not answer gives the reason", async () => {
  const transport = createRouterTransport(({ service }) => {
    service(WorldLink, { getPlace: () => new Promise(() => undefined) });
    service(StorageHardware, {
      getAxes: () => ({}),
      moveAxes: () => {
        throw new ConnectError("away", Code.Unavailable);
      },
    });
  });
  const axes = new WorldAxes(transport, "storage-robot-1");

  expect(await new WorldPlaces(transport, 20).readPart("storage-1-1")).toMatchObject({
    kind: "unavailable",
  });
  expect(await axes.read()).toEqual({
    kind: "unavailable",
    message: "The world program did not send the positions of the robot.",
  });
  expect(await axes.move(position, 1)).toEqual({
    kind: "unavailable",
    message: "The world program did not do a request: [unavailable] away",
  });
});
