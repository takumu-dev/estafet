import { RunClock } from "@estafet/common/clock";
import { expect, test } from "vitest";

import { plannedMover } from "./planned-mover.js";

test("a part arrives after exactly the planned time", async () => {
  const clock = new RunClock();
  clock.advanceTo(100);
  const puts: unknown[] = [];
  const move = plannedMover(
    clock,
    (part, place) => {
      puts.push([part, place, clock.now]);
      return Promise.resolve(undefined);
    },
    14,
  );

  const end = move("B1", "storage-in", "storage-2-3", clock.hold());
  clock.advanceTo(113.5);
  await new Promise(setImmediate);
  expect(puts).toEqual([]);

  clock.advanceTo(114);
  expect(await end).toEqual({ state: "done" });
  expect(puts).toEqual([["B1", "storage-2-3", 114]]);
});

test("a part that cannot arrive fails the order", async () => {
  const clock = new RunClock();
  const problem = { kind: "unavailable", message: "The place is full." } as const;
  const move = plannedMover(clock, () => Promise.resolve(problem), 0);

  expect(await move("B1", "storage-in", "storage-2-3", clock.hold())).toEqual({
    state: "failed",
    failure: "The place is full.",
  });
});
