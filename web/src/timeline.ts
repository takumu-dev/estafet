import type { Run, Step } from "./run.js";

/** A bar on the timeline. The numbers are in percent of the full width. */
export interface Bar {
  readonly left: number;
  readonly width: number;
}

export interface TimelineStep {
  readonly step: Step;
  readonly planned: Bar;
  /** Not there before the step starts. */
  readonly actual: Bar | undefined;
}

export interface Timeline {
  readonly rows: readonly { readonly device: string; readonly steps: readonly TimelineStep[] }[];
  readonly ticks: readonly { readonly time: number; readonly left: number }[];
  /** The clock of the run, or undefined after the run. */
  readonly now: number | undefined;
}

const tickSteps = [5, 10, 15, 30, 60, 120, 300, 600, 1200, 1800, 3600];
const mostTicks = 8;

/** Puts the plan and the actual run on one time axis, with one row for each device. */
export function makeTimeline(run: Run): Timeline {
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
    rows: run.devices.map((device) => ({
      device: device.name,
      steps: run.steps
        .filter((step) => step.planned.device === device.name)
        .map((step) => ({
          step,
          planned: toBar(step.planned.start, step.planned.end),
          actual:
            step.startedAt === null
              ? undefined
              : toBar(step.startedAt, step.endedAt ?? run.endedAt ?? run.time),
        })),
    })),
    ticks: Array.from({ length: Math.round(end / tickStep) + 1 }, (_, index) => ({
      time: index * tickStep,
      left: toPercent(index * tickStep),
    })),
    now: isActive && run.startedAt !== null ? toPercent(run.time) : undefined,
  };
}
