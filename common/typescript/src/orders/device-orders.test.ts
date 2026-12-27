import { expect, test } from "vitest";

import { RunClock } from "../clock/index.js";
import { DeviceOrders, type Work } from "./index.js";

const names = { device: "machine", program: "test program" };

test("an error in one start does not stop the later ones", async () => {
  const orders = new DeviceOrders(new RunClock(), names);
  const work: Work = { kind: "work", run: () => Promise.resolve({ state: "done" }) };

  const broken = orders.start({ order: 7 }, () => Promise.reject(new Error("A mistake.")));
  const next = orders.start({ order: 8 }, () => Promise.resolve(work));

  await expect(broken).rejects.toThrow("A mistake.");
  expect(await next).toMatchObject({ kind: "started", order: { order: 8 } });
});

test("work that fails gives a failed order with the reason, and the device is free again", async () => {
  const states: string[] = [];
  const orders = new DeviceOrders(new RunClock(), names, ({ state }) => {
    states.push(state);
  });
  const fails: Work = {
    kind: "work",
    run: () => Promise.resolve({ state: "failed", failure: "It is stuck." }),
  };

  await orders.start({ order: 7 }, () => Promise.resolve(fails));
  await new Promise(setImmediate);

  expect(orders.get(7)).toEqual({
    order: 7,
    state: "failed",
    failure: "It is stuck.",
    acceptedAt: 0,
    endedAt: 0,
  });
  expect(states).toEqual(["running", "failed"]);
  expect((await orders.start({ order: 8 }, () => Promise.resolve(fails))).kind).toBe("started");
});
