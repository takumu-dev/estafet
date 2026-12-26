import { createClient } from "graphql-sse";
import { z } from "zod";
import { runEventsQuery, runQuery, runSchema, type Run } from "./run.js";

/** The page gets the run from here, and it does not know the API of the scheduler. */
export interface RunSource {
  /** Reads the full state of the run. */
  readRun(signal: AbortSignal): Promise<Run>;

  /**
   * Calls `onChange` after the connection opens, and then after each change of the run. Ends when
   * the connection ends.
   */
  watchChanges(onChange: () => Promise<void>, signal: AbortSignal): Promise<void>;
}

/** The longest time for an answer of the scheduler. */
const answerMs = 5000;

const answerSchema = z.object({ data: z.object({ run: runSchema }) });

/** Reads the run from the GraphQL API of the scheduler. */
export function connectScheduler(url: string): RunSource {
  return {
    async readRun(signal) {
      const response = await fetch(url, {
        method: "POST",
        headers: { "content-type": "application/json", accept: "application/json" },
        body: JSON.stringify({ query: runQuery }),
        signal: AbortSignal.any([signal, AbortSignal.timeout(answerMs)]),
      });
      return answerSchema.parse(await response.json()).data.run;
    },

    async watchChanges(onChange, signal) {
      // The page connects again itself, because it must read the full state after that.
      const client = createClient({ url, retryAttempts: 0 });
      const stop = (): void => {
        client.dispose();
      };
      signal.addEventListener("abort", stop, { once: true });
      try {
        const events = client.iterate({ query: runEventsQuery });
        while (!(await events.next()).done) {
          await onChange();
        }
      } finally {
        signal.removeEventListener("abort", stop);
        client.dispose();
      }
    },
  };
}
