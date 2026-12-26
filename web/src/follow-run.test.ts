import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { exampleRun } from "./example-run.js";
import { followClock, followRun } from "./follow-run.js";
import type { RunSource } from "./run-source.js";

/** A scheduler with a prepared list of connections. Each one has a number of changes. */
function fakeSource(connections: number[]): RunSource {
  let time = 0;
  return {
    readRun: () => Promise.resolve({ ...exampleRun, time: ++time }),
    async watchChanges(onChange, signal) {
      const changes = connections.shift();
      if (changes === undefined) {
        // The last connection stays open.
        await new Promise((resolve) => {
          signal.addEventListener("abort", resolve);
        });
        return;
      }
      if (changes === 0) {
        throw new Error("no connection");
      }
      for (let change = 0; change < changes; change++) {
        await onChange();
      }
    },
  };
}

describe("following a run", () => {
  const stop = new AbortController();
  let events: (number | boolean)[] = [];
  const listener = {
    onRun: (run: typeof exampleRun) => {
      events.push(run.time);
    },
    onConnection: (isConnected: boolean) => {
      events.push(isConnected);
    },
  };

  beforeEach(() => {
    events = [];
    vi.useFakeTimers();
  });
  afterEach(() => {
    vi.useRealTimers();
  });

  it("reads the run after each change, and again after a new connection", async () => {
    void followRun(fakeSource([2, 0, 1]), listener, stop.signal);

    await vi.advanceTimersByTimeAsync(0);
    expect(events).toEqual([1, true, 2, true, false]);

    await vi.advanceTimersByTimeAsync(1000);
    expect(events.slice(5)).toEqual([false]);

    await vi.advanceTimersByTimeAsync(1000);
    expect(events.slice(6)).toEqual([3, true, false]);
  });

  it("does nothing after the stop", async () => {
    const ownStop = new AbortController();
    const end = followRun(fakeSource([]), listener, ownStop.signal);

    ownStop.abort();
    await end;

    expect(events).toEqual([]);
  });

  it("reads the clock each second until the stop", async () => {
    const ownStop = new AbortController();
    const end = followClock(fakeSource([]), listener.onRun, ownStop.signal);

    await vi.advanceTimersByTimeAsync(2500);
    ownStop.abort();
    await end;
    await vi.advanceTimersByTimeAsync(5000);

    expect(events).toEqual([1, 2]);
  });
});
