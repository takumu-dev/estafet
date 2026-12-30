import type { Problem } from "./problems.js";
import type { Run, Step } from "./run.js";

/** A bar on the timeline. The numbers are in percent of the full width. */
export interface Bar {
  readonly left: number;
  readonly width: number;
}

export interface TimelineStep {
  readonly step: Step;
  /** The space of the two bars together. */
  readonly box: Bar;
  readonly planned: Bar;
  /** Not there before the step starts. */
  readonly actual: Bar | undefined;
}

/** The time of a new plan, or of a search that found no new plan. */
export interface PlanMark {
  readonly time: number;
  readonly left: number;
  /** Marks that are near each other have different levels, so that people can read all of them. */
  readonly level: number;
  /** The number of the new plan. Without one, the old plan continued. */
  readonly plan: number | undefined;
  readonly reason: string;
}

/** A problem that a person made, in the row of its device. */
export interface ProblemMark {
  readonly problem: Problem;
  /** The time when the person made it. */
  readonly left: number;
  /** The additional time until now, or undefined before its start. */
  readonly delay: Bar | undefined;
}

export interface TimelineRow {
  readonly name: string;
  readonly steps: readonly TimelineStep[];
  readonly problems: readonly ProblemMark[];
}

export interface Timeline {
  readonly rows: readonly TimelineRow[];
  /** In the order of their times. */
  readonly marks: readonly PlanMark[];
  readonly ticks: readonly { readonly time: number; readonly left: number }[];
  /** The clock of the run, or undefined after the run. */
  readonly now: number | undefined;
}

const tickSteps = [5, 10, 15, 30, 60, 120, 300, 600, 1200, 1800, 3600];
const mostTicks = 8;

/** The space that a mark needs, in percent of the full width. */
const markWidth = 2.5;

/**
 * Puts the plan and the actual run on one time axis, with one row for each device and each vehicle. A
 * step of a transport goes to the row of its vehicle when the fleet manager selected the vehicle.
 */
export function makeTimeline(run: Run, problems: readonly Problem[] = []): Timeline {
  const isActive = run.endedAt === null;
  const longest = Math.max(
    1,
    ...run.steps.map((step) => step.planned.end),
    ...run.steps.map((step) => step.endedAt ?? 0),
    isActive && run.startedAt !== null ? run.time : 0,
  );
  const tickStep = tickSteps.find((step) => longest / step <= mostTicks) ?? longest;
  const end = Math.ceil(longest / tickStep) * tickStep;
  const toPercent = (time: number): number => (time / end) * 100;
  const toBar = (from: number, to: number): Bar => ({
    left: toPercent(from),
    width: toPercent(Math.max(0, to - from)),
  });

  return {
    rows: [...run.devices, ...run.vehicles].map(({ name }) => ({
      name,
      steps: run.steps
        .filter((step) => (step.vehicle ?? step.planned.device) === name)
        .map((step) => {
          const planned = toBar(step.planned.start, step.planned.end);
          const actual =
            step.startedAt === null
              ? undefined
              : toBar(step.startedAt, step.endedAt ?? run.endedAt ?? run.time);
          return { step, box: around(planned, actual ?? planned), planned, actual };
        }),
      problems: problems
        .filter(({ device }) => device === name)
        .map((problem) => ({
          problem,
          left: toPercent(problem.reportedAt),
          delay:
            problem.startedAt === null
              ? undefined
              : toBar(
                  problem.startedAt,
                  Math.min(problem.startedAt + problem.seconds, run.endedAt ?? run.time),
                ),
        })),
    })),
    marks: makeMarks(run, toPercent),
    ticks: Array.from({ length: Math.round(end / tickStep) + 1 }, (_, index) => ({
      time: index * tickStep,
      left: toPercent(index * tickStep),
    })),
    now: isActive && run.startedAt !== null ? toPercent(run.time) : undefined,
  };
}

function makeMarks(run: Run, toPercent: (time: number) => number): PlanMark[] {
  const changes = [
    ...run.plans.map(({ number, madeAt, reason }) => ({ time: madeAt, plan: number, reason })),
    ...run.missedPlans.map(({ time, reason }) => ({ time, plan: undefined, reason })),
  ].toSorted((one, other) => one.time - other.time);
  // The position of the last mark on each level.
  const lastOnLevel: number[] = [];
  return changes.map((change) => {
    const left = toPercent(change.time);
    const free = lastOnLevel.findIndex((last) => left - last >= markWidth);
    const level = free === -1 ? lastOnLevel.length : free;
    lastOnLevel[level] = left;
    return { ...change, left, level };
  });
}

/** The smallest bar that contains the two bars. */
function around(one: Bar, other: Bar): Bar {
  const left = Math.min(one.left, other.left);
  return { left, width: Math.max(one.left + one.width, other.left + other.width) - left };
}
