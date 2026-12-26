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

test("the clock is idle when all work ended", async () => {
  const clock = new RunClock();
  const [first, second] = [clock.hold(), clock.hold()];
  let isIdle = false;
  const idle = clock.waitUntilIdle().then(() => {
    isIdle = true;
  });

  first.release();
  // A second release does not end the work of a different one.
  first.release();
  await new Promise(setImmediate);
  expect(isIdle).toBe(false);

  second.release();
  await idle;
});

test("the clock is idle while its work waits, and not before the work ends after that", async () => {
  const clock = new RunClock();
  const ends: number[] = [];
  const hold = clock.hold();
  const work = async (): Promise<void> => {
    await hold.waitUntil(2);
    // The clock does not wait for the time of the computer, only for this work.
    await new Promise(setImmediate);
    ends.push(clock.now);
    hold.release();
  };
  const working = work();
  await clock.waitUntilIdle();
  expect(ends).toEqual([]);

  clock.advanceTo(2);
  await clock.waitUntilIdle();

  expect(ends).toEqual([2]);
  await working;
});

test("work does not wait for a time that is there", async () => {
  const clock = new RunClock();
  clock.advanceTo(2);

  await clock.hold().waitUntil(2);

  // The work still holds the clock.
  let isIdle = false;
  void clock.waitUntilIdle().then(() => {
    isIdle = true;
  });
  await new Promise(setImmediate);
  expect(isIdle).toBe(false);
});

test("the clock knows if there was work since the last question", async () => {
  const clock = new RunClock();
  expect(clock.takeWorked()).toBe(false);

  const hold = clock.hold();
  expect(clock.takeWorked()).toBe(true);
  const waiting = hold.waitUntil(1);
  clock.advanceTo(0.5);
  expect(clock.takeWorked()).toBe(false);

  clock.advanceTo(1);
  expect(clock.takeWorked()).toBe(true);
  await waiting;
});
