import { useEffect, useState } from "react";
import type { NewProblem, ProblemSource } from "./problem-source.js";
import type { ProblemList } from "./problems.js";
import type { Run } from "./run.js";
import { isAborted, wait } from "./wait.js";

const readMs = 1000;

/** The problems of the run, and a way to make one. */
export interface RunProblems {
  /** Undefined without a world program. The page then has no buttons for problems. */
  readonly list: ProblemList | undefined;
  readonly makeProblem: (device: string) => Promise<NewProblem>;
}

/**
 * Keeps the newest state of the problems. It is undefined when no world program answers, for example
 * when the scheduler runs with real devices.
 */
export function useProblems(
  source: ProblemSource,
  run: Run | undefined,
  isConnected: boolean,
): RunProblems {
  // The problems of an earlier run are not interesting any more.
  const [last, setLast] = useState<{ run: string; list: ProblemList }>();
  const [changes, setChanges] = useState(0);
  const name = run?.name;
  const isRunning = run?.state === "RUNNING";

  useEffect(() => {
    if (!isConnected || name === undefined) {
      return undefined;
    }
    const stop = new AbortController();
    void followProblems(source, isRunning, stop.signal, (list) => {
      setLast({ run: name, list });
    });
    return () => {
      stop.abort();
    };
  }, [source, name, isRunning, isConnected, changes]);

  return {
    list: last !== undefined && last.run === name ? last.list : undefined,
    async makeProblem(device) {
      const result = await source.makeProblem(device);
      // The page shows the new problem immediately, and not only after the next second.
      setChanges((count) => count + 1);
      return result;
    },
  };
}

/** Reads the problems until the first answer, and then each second during the run. */
async function followProblems(
  source: ProblemSource,
  isRunning: boolean,
  signal: AbortSignal,
  onList: (list: ProblemList) => void,
): Promise<void> {
  while (!isAborted(signal)) {
    const list = await source.readProblems(signal).catch(() => undefined);
    if (list !== undefined && !isAborted(signal)) {
      onList(list);
      if (!isRunning) {
        return;
      }
    }
    await wait(readMs, signal);
  }
}
