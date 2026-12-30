import { z } from "zod";
import { problemListSchema, problemSchema, type Problem, type ProblemList } from "./problems.js";

/** What the world program did with a request for a problem. */
export type NewProblem =
  | { readonly kind: "made"; readonly problem: Problem }
  | { readonly kind: "refused"; readonly reason: string }
  /** Nobody knows if the device has the problem. */
  | { readonly kind: "failed" };

/** The page reads and makes problems here. The scheduler does not know about them. */
export interface ProblemSource {
  /** Reads all problems of the run. */
  readProblems(signal: AbortSignal): Promise<ProblemList>;
  /** Makes a machine slow, or stops a vehicle. */
  makeProblem(device: string): Promise<NewProblem>;
}

/** The longest time for an answer of the world program. */
const answerMs = 5000;

const refusalSchema = z.object({ message: z.string() });

/** Uses the REST API of the world program. */
export function connectWorld(url: string): ProblemSource {
  async function ask(init: RequestInit): Promise<{ isOk: boolean; body: unknown }> {
    const response = await fetch(url, init);
    return { isOk: response.ok, body: await response.json() };
  }

  return {
    async readProblems(signal) {
      const limit = AbortSignal.any([signal, AbortSignal.timeout(answerMs)]);
      return problemListSchema.parse((await ask({ signal: limit })).body);
    },

    async makeProblem(device) {
      const answer = await ask({
        method: "POST",
        headers: { "content-type": "application/json" },
        body: JSON.stringify({ device }),
        signal: AbortSignal.timeout(answerMs),
      }).catch(() => undefined);
      const problem = problemSchema.safeParse(answer?.body);
      if (answer?.isOk === true && problem.success) {
        return { kind: "made", problem: problem.data };
      }
      const refusal = refusalSchema.safeParse(answer?.body);
      return refusal.success
        ? { kind: "refused", reason: refusal.data.message }
        : { kind: "failed" };
    },
  };
}
