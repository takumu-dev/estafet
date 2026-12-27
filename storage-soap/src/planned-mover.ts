import type { MovePart, Unavailable } from "./storage.js";

/** Puts a part into a place immediately. */
export type PutPart = (part: string, place: string) => Promise<Unavailable | undefined>;

/** Moves each part in exactly the planned time, in a world without a robot. */
export function plannedMover(
  clock: { readonly now: number },
  putPart: PutPart,
  seconds: number,
): MovePart {
  return async (part, _origin, target, hold) => {
    await hold.waitUntil(clock.now + seconds);
    const problem = await putPart(part, target);
    return problem === undefined
      ? { state: "done" }
      : { state: "failed", failure: problem.message };
  };
}
