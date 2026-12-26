import type { Run } from "./run.js";
import type { RunSource } from "./run-source.js";

export interface RunListener {
  onRun(run: Run): void;
  onConnection(isConnected: boolean): void;
}

const retryMs = 1000;
const clockMs = 1000;

/**
 * Reads the run after each change until the signal. When the connection stops, it connects again
 * and reads the full state, so the page misses no change.
 */
export async function followRun(
  source: RunSource,
  listener: RunListener,
  signal: AbortSignal,
): Promise<void> {
  while (!signal.aborted) {
    try {
      await source.watchChanges(async () => {
        listener.onRun(await source.readRun(signal));
        listener.onConnection(true);
      }, signal);
    } catch {
      // The reason is not important: each problem has the same solution.
    }
    if (!isAborted(signal)) {
      listener.onConnection(false);
      await wait(retryMs, signal);
    }
  }
}

/** Reads the run each second. The clock of the run moves also without a change. */
export async function followClock(
  source: RunSource,
  onRun: (run: Run) => void,
  signal: AbortSignal,
): Promise<void> {
  for (;;) {
    await wait(clockMs, signal);
    if (isAborted(signal)) {
      return;
    }
    try {
      onRun(await source.readRun(signal));
    } catch {
      // followRun shows that there is no connection.
    }
  }
}

function isAborted(signal: AbortSignal): boolean {
  return signal.aborted;
}

function wait(milliseconds: number, signal: AbortSignal): Promise<void> {
  return new Promise((resolve) => {
    if (signal.aborted) {
      resolve();
      return;
    }
    const end = (): void => {
      clearTimeout(timer);
      signal.removeEventListener("abort", end);
      resolve();
    };
    const timer = setTimeout(end, milliseconds);
    signal.addEventListener("abort", end);
  });
}
