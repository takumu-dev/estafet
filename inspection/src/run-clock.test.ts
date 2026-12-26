import { expect, test } from "vitest";

import { RunClock } from "./run-clock.js";

test("the clock wakes only those who wait for a time that is over", async () => {
  const clock = new RunClock();
  const awake: number[] = [];
  const waits = [3, 1, 2].map(async (time) => {
    await clock.waitUntil(time);
    awake.push(time);
  });

  clock.advanceTo(2);
  await new Promise(setImmediate);
  expect(awake).toEqual([1, 2]);

  clock.advanceTo(3);
  await Promise.all(waits);
  expect(awake).toEqual([1, 2, 3]);
});

test("the clock never goes back", async () => {
  const clock = new RunClock();
  clock.advanceTo(5);
  clock.advanceTo(4);

  expect(clock.now).toBe(5);
  await clock.waitUntil(5);
});
