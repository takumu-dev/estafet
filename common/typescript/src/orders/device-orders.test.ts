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

test("a stop fails the active order, and the end of its work changes nothing", async () => {
  const orders = new DeviceOrders(new RunClock(), names);
  let end: () => void = () => undefined;
  const slow: Work = {
    kind: "work",
    run: () =>
      new Promise((resolve) => {
        end = () => {
          resolve({ state: "done" });
        };
      }),
  };
  await orders.start({ order: 7 }, () => Promise.resolve(slow));

  await orders.stop(Promise.resolve());
  end();
  await new Promise(setImmediate);

  expect(orders.get(7)).toMatchObject({ state: "failed", failure: "The test program stopped." });
});

test("a device that stops while it looks for the part does not start the work", async () => {
  const orders = new DeviceOrders(new RunClock(), names);
  let hasStarted = false;
  const work: Work = {
    kind: "work",
    run: () => {
      hasStarted = true;
      return Promise.resolve({ state: "done" });
    },
  };

  const result = await orders.start({ order: 7 }, async () => {
    await orders.stop(Promise.resolve());
    return work;
  });

  expect(result).toEqual({
    kind: "refused",
    reason: "unavailable",
    message: "The test program stops.",
  });
  expect(hasStarted).toBe(false);
  expect(orders.get(7)).toBeUndefined();
});
