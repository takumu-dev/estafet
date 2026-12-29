import { expect, test } from "vitest";

import { RunClock } from "../clock/index.js";
import { DeviceOrders, type Work } from "./index.js";

const names = { device: "machine", program: "test program" };

const never = (): Promise<never> => new Promise(() => undefined);
const atOnce = (): Promise<void> => Promise.resolve();

/** Work that ends when the test says so. */
function slowWork(): { readonly work: Work; readonly end: () => void } {
  let end: () => void = () => undefined;
  const ended = new Promise<void>((resolve) => {
    end = resolve;
  });
  return {
    work: { kind: "work", run: () => ended.then(() => ({ state: "done" })) },
    end: () => {
      end();
    },
  };
}

/** Tells if the stop ended after all work that is possible now. */
async function hasEnded(stopping: Promise<void>): Promise<boolean> {
  const open = new Promise<false>((resolve) => setImmediate(resolve, false));
  return Promise.race([stopping.then(() => true), open]);
}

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
  const { work, end } = slowWork();
  await orders.start({ order: 7 }, () => Promise.resolve(work));

  await orders.stop({ order: atOnce, lastState: atOnce });
  end();
  await new Promise(setImmediate);

  expect(orders.get(7)).toMatchObject({ state: "failed", failure: "The test program stopped." });
});

test.each<[string, (orders: DeviceOrders<{ order: number }, unknown, never>) => unknown]>([
  ["asks for the order", (orders) => orders.get(7)],
  // The scheduler does this after a lost connection.
  ["sends the order again", (orders) => orders.start({ order: 7 }, never)],
])("a stop waits until somebody %s and gets its last state", async (_name, read) => {
  const orders = new DeviceOrders<{ order: number }, unknown, never>(new RunClock(), names);
  const { work, end } = slowWork();
  await orders.start({ order: 7 }, () => Promise.resolve(work));

  const stopping = orders.stop({ order: never, lastState: never });
  expect(orders.get(7)?.state).toBe("running");
  end();
  expect(await hasEnded(stopping)).toBe(false);
  await read(orders);

  expect(await hasEnded(stopping)).toBe(true);
});

test("a stop does not wait longer than its limit for somebody who wants the last state", async () => {
  const orders = new DeviceOrders(new RunClock(), names);
  const { work, end } = slowWork();
  await orders.start({ order: 7 }, () => Promise.resolve(work));

  const stopping = orders.stop({ order: never, lastState: atOnce });
  expect(await hasEnded(stopping)).toBe(false);
  end();

  expect(await hasEnded(stopping)).toBe(true);
});

test("a stop does not wait when somebody has the last state of each order", async () => {
  const orders = new DeviceOrders(new RunClock(), names);
  const { work, end } = slowWork();
  await orders.start({ order: 7 }, () => Promise.resolve(work));
  end();
  await new Promise(setImmediate);
  expect(orders.get(7)?.state).toBe("done");

  expect(await hasEnded(orders.stop({ order: never, lastState: never }))).toBe(true);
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
    await orders.stop({ order: atOnce, lastState: never });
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
