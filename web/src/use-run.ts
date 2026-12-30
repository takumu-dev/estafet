import { useEffect, useState } from "react";
import { followClock, followRun } from "./follow-run.js";
import type { Run } from "./run.js";
import type { RunSource } from "./run-source.js";

/** Keeps the newest state of the run, and tells if the scheduler answers. */
export function useRun(source: RunSource): { run: Run | undefined; isConnected: boolean } {
  const [run, setRun] = useState<Run>();
  const [isConnected, setIsConnected] = useState(false);

  useEffect(() => {
    const stop = new AbortController();
    void followRun(
      source,
      {
        onRun: (next) => {
          setRun((last) => takeNewer(last, next));
        },
        onConnection: setIsConnected,
      },
      stop.signal,
    );
    return () => {
      stop.abort();
    };
  }, [source]);

  const isRunning = isConnected && run?.state === "RUNNING";
  useEffect(() => {
    if (!isRunning) {
      return undefined;
    }
    const stop = new AbortController();
    void followClock(
      source,
      (next) => {
        setRun((last) => takeNewer(last, next));
      },
      stop.signal,
    );
    return () => {
      stop.abort();
    };
  }, [source, isRunning]);

  return { run, isConnected };
}

/** Two answers can come in the wrong order, and an old one must not replace a new one. */
function takeNewer(last: Run | undefined, next: Run): Run {
  return last?.name === next.name && last.time > next.time ? last : next;
}
