import { expect, test } from "vitest";

import { Transports } from "./transports.js";

const request = { order: 7, part: "B1", startArea: "machining", endArea: "inspection" };

test("a transport cannot go to a state that is not the next one", () => {
  const transports = new Transports();
  const accepted = transports.add(request, 5);
  const atEnd = { state: "at_end", vehicle: "vehicle-1", dock: "inspection-dock-1" } as const;

  expect(() => transports.change(accepted, atEnd, 6)).toThrow(
    "A transport cannot go from accepted to at_end.",
  );
  expect(transports.get(7)).toBe(accepted);
});

test("a transport that failed has no next state", () => {
  const transports = new Transports();
  const accepted = transports.add(request, 5);
  const failure = { state: "failed", failure: "No vehicle can work." } as const;
  const failed = transports.change(accepted, failure, 6);

  expect(() => transports.change(failed, failure, 7)).toThrow();
  expect(transports.active).toEqual([]);
});
