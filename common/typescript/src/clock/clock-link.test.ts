import { Code, ConnectError, createRouterTransport } from "@connectrpc/connect";
import { expect, test } from "vitest";

import { Clock } from "../generated/clock/clock_pb.js";
import { followClock } from "./clock-link.js";
import { Mailbox } from "./mailbox.js";
import { RunClock } from "./run-clock.js";

test("the clock follows the time of the run until the program stops", async () => {
  const clock = new RunClock();
  // This clock needs no confirmation, so the work does not stop it.
  clock.hold();
  const stop = new AbortController();
  const transport = createRouterTransport(({ service }) => {
    service(Clock, {
      async *follow(_, { signal }) {
        yield { time: 1 };
        yield { time: 2.5 };
        await new Promise((resolve) => {
          signal.addEventListener("abort", resolve);
        });
      },
    });
  });
  const warnings: string[] = [];
  const following = followClock({
    ...{ transport, program: "device-1", clock, signal: stop.signal },
    warn: (message) => {
      warnings.push(message);
    },
  });

  await clock.waitUntil(2.5);
  stop.abort();
  await following;

  expect(clock.now).toBe(2.5);
  expect(warnings).toEqual([]);
});

test("a program confirms a time when its work ended", async () => {
  const clock = new RunClock();
  const hold = clock.hold();
  const stop = new AbortController();
  const contents: unknown[] = [];
  const allConfirmed = new Promise<void>((resolve) => {
    const transport = createRouterTransport(({ service }) => {
      service(Clock, {
        async *follow(requests, { signal }) {
          const messages = requests[Symbol.asyncIterator]();
          const read = async (): Promise<void> => {
            const next = await messages.next();
            contents.push(next.done === true ? undefined : next.value.content);
          };
          await read();
          for (const time of [1, 1.5]) {
            yield { time, mustConfirm: true };
            await read();
          }
          resolve();
          await new Promise((end) => {
            signal.addEventListener("abort", end);
          });
        },
      });
    });
    void followClock({
      ...{ transport, program: "device-1", clock, signal: stop.signal },
      warn: () => undefined,
    });
  });
  await clock.waitUntil(1);
  await new Promise(setImmediate);
  expect(contents).toHaveLength(1);

  hold.release();
  await allConfirmed;
  stop.abort();

  expect(contents).toMatchObject([
    { case: "join", value: { program: "device-1" } },
    { case: "confirmation", value: { worked: true } },
    { case: "confirmation", value: { worked: false } },
  ]);
});

test("a program confirms its work again after a lost connection", async () => {
  const clock = new RunClock();
  const hold = clock.hold();
  const stop = new AbortController();
  const contents: unknown[] = [];
  let connections = 0;
  const allConfirmed = new Promise<void>((resolve) => {
    const transport = createRouterTransport(({ service }) => {
      service(Clock, {
        async *follow(requests) {
          connections += 1;
          const messages = requests[Symbol.asyncIterator]();
          await messages.next();
          yield { time: 1, mustConfirm: true };
          if (connections === 1) {
            // The connection stops before the world gets the confirmation.
            throw new ConnectError("away", Code.Unavailable);
          }
          for (const time of [1.5, 2]) {
            const next = await messages.next();
            contents.push(next.done === true ? undefined : next.value.content.value);
            yield { time, mustConfirm: true };
          }
          resolve();
        },
      });
    });
    void followClock({
      ...{ transport, program: "device-1", clock, signal: stop.signal },
      warn: () => undefined,
    });
  });
  await clock.waitUntil(1);
  await new Promise(setImmediate);
  hold.release();

  await allConfirmed;
  stop.abort();

  expect(contents).toMatchObject([{ worked: true }, { worked: false }]);
});

test("a program confirms with its reports, and when it has all messages for the time", async () => {
  const clock = new RunClock();
  const mailbox = new Mailbox();
  const stop = new AbortController();
  mailbox.countReceived("vehicle-1");
  let isConfirmed = false;
  const confirmation = new Promise((resolve) => {
    const transport = createRouterTransport(({ service }) => {
      service(Clock, {
        async *follow(requests, { signal }) {
          const messages = requests[Symbol.asyncIterator]();
          await messages.next();
          yield { time: 1, mustConfirm: true, messages: [{ program: "vehicle-1", count: 2 }] };
          const next = await messages.next();
          isConfirmed = true;
          resolve(next.done === true ? undefined : next.value.content.value);
          await new Promise((end) => {
            signal.addEventListener("abort", end);
          });
        },
      });
    });
    void followClock({
      ...{ transport, program: "device-1", clock, signal: stop.signal, mailbox },
      warn: () => undefined,
      takeNewReports: () => [
        { order: 7, count: 3 },
        { order: 8, count: 1 },
      ],
    });
  });
  await clock.waitUntil(1);
  await new Promise(setImmediate);
  expect(isConfirmed).toBe(false);

  mailbox.countReceived("vehicle-1");
  mailbox.countSent("vehicle-1");

  expect(await confirmation).toMatchObject({
    worked: false,
    reports: [
      { order: 7, count: 3 },
      { order: 8, count: 1 },
    ],
    messages: [{ program: "vehicle-1", count: 1 }],
  });
  stop.abort();
});
