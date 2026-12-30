import { createClient } from "graphql-sse";
import { z } from "zod";
import { releaseQuery, runEventsQuery, runQuery, runSchema, type Run } from "./run.js";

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

/** What the scheduler did with a request for a spare part. */
export type Release =
  | { readonly kind: "released"; readonly part: string }
  | { readonly kind: "refused"; readonly reason: string }
  /** Nobody knows if the scheduler released the part. */
  | { readonly kind: "failed" };

/** The page changes the run only with this. */
export interface RunControls {
  /** Brings the next spare part of a type into the run. */
  releasePart(type: string): Promise<Release>;
}

/** The longest time for an answer of the scheduler. */
const answerMs = 5000;

const runAnswerSchema = z.object({ data: z.object({ run: runSchema }) });
const releaseAnswerSchema = z.object({
  data: z.object({
    releasePart: z.union([
      z.object({ part: z.string(), refusal: z.null() }),
      z.object({ part: z.null(), refusal: z.string() }),
    ]),
  }),
});

/** Uses the GraphQL API of the scheduler. */
export function connectScheduler(url: string): RunSource & RunControls {
  async function ask(request: object, signal: AbortSignal): Promise<unknown> {
    const response = await fetch(url, {
      method: "POST",
      headers: { "content-type": "application/json", accept: "application/json" },
      body: JSON.stringify(request),
      signal,
    });
    return response.json();
  }

  return {
    async readRun(signal) {
      const limit = AbortSignal.any([signal, AbortSignal.timeout(answerMs)]);
      return runAnswerSchema.parse(await ask({ query: runQuery }, limit)).data.run;
    },

    async releasePart(type) {
      const request = { query: releaseQuery, variables: { type } };
      const answer = await ask(request, AbortSignal.timeout(answerMs)).catch(() => undefined);
      const checked = releaseAnswerSchema.safeParse(answer);
      if (!checked.success) {
        return { kind: "failed" };
      }
      const { part, refusal } = checked.data.data.releasePart;
      return part === null ? { kind: "refused", reason: refusal } : { kind: "released", part };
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
