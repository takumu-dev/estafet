import type { Part, Run, Step, TimeLimit } from "./run.js";

/** GOOD is not longer than the planned limit, and TOO_LONG is longer than the maximum. */
export type WaitResult = "GOOD" | "LATE" | "TOO_LONG";

/** The time of one part between two processes, in seconds. */
export interface Wait {
  readonly part: string;
  /** The number of the step before the wait. */
  readonly number: number;
  /** Not there when the part was rejected, because no plan has the next process then. */
  readonly planned: number | undefined;
  /** Not there before the first process ends. */
  readonly actual: number | undefined;
  /** The part waits now. */
  readonly isActive: boolean;
  readonly result: WaitResult;
}

export interface WaitGroup {
  readonly limit: TimeLimit;
  readonly waits: readonly Wait[];
}

/** Finds the waits that have a limit, with the waits in the order of the plan. */
export function findWaits(run: Run): WaitGroup[] {
  const machineTypes = new Map(run.devices.map(({ name, machineType }) => [name, machineType]));
  const typeOf = (step: Step): string | null | undefined => machineTypes.get(step.planned.device);
  const processes = run.parts.map((part) => ({
    part,
    steps: run.steps
      .filter(({ planned }) => planned.part === part.name && planned.task === "PROCESS")
      .toSorted((one, other) => one.planned.start - other.planned.start),
  }));
  return run.timeLimits.map((limit) => ({
    limit,
    waits: processes
      .flatMap(({ part, steps }) =>
        steps.map((last, index) => ({ part, last, next: steps[index + 1] })),
      )
      .filter(({ last }) => typeOf(last) === limit.after)
      .toSorted((one, other) => one.last.planned.end - other.last.planned.end)
      .flatMap(({ part, last, next }) => {
        if (next) {
          return typeOf(next) === limit.before ? [measure(last, next, limit, run)] : [];
        }
        return findRejectedWait(part, last, limit);
      }),
  }));
}

function measure(last: Step, next: Step, limit: TimeLimit, run: Run): Wait {
  const planned = Math.max(0, next.planned.start - endInPlanOf(next, last, run));
  const end = next.startedAt ?? run.endedAt ?? run.time;
  const actual = last.endedAt === null ? undefined : Math.max(0, end - last.endedAt);
  return {
    part: next.planned.part,
    number: last.planned.number,
    planned,
    actual,
    isActive: actual !== undefined && next.startedAt === null && run.endedAt === null,
    result: compare(actual ?? planned, limit),
  };
}

/** The new plan of a part that waited too long has no next process. */
function findRejectedWait(part: Part, last: Step, limit: TimeLimit): Wait[] {
  if (part.rejection === null || last.endedAt === null) {
    return [];
  }
  const actual = part.rejection.time - last.endedAt;
  const result = compare(actual, limit);
  // A part can also have a different reason for its rejection.
  return result === "TOO_LONG"
    ? [
        {
          part: part.name,
          number: last.planned.number,
          planned: undefined,
          actual,
          isActive: false,
          result,
        },
      ]
    : [];
}

/** Returns when `last` ends for the plan that made `next`. A later plan knows what really happened. */
function endInPlanOf(next: Step, last: Step, run: Run): number {
  const madeAt = run.plans.find(({ number }) => number === next.plan)?.madeAt;
  if (madeAt === undefined || next.plan === last.plan) {
    return last.planned.end;
  }
  if (last.endedAt !== null && last.endedAt <= madeAt) {
    return last.endedAt;
  }
  return last.startedAt === null
    ? last.planned.end
    : last.startedAt + last.planned.end - last.planned.start;
}

function compare(seconds: number, limit: TimeLimit): WaitResult {
  if (seconds > limit.maximum) {
    return "TOO_LONG";
  }
  return seconds > limit.planned ? "LATE" : "GOOD";
}
