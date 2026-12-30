import { describe, expect, it } from "vitest";
import { exampleRun, exampleRunWithVehicles } from "./example-run.js";
import type { Problem } from "./problems.js";
import { makeTimeline } from "./timeline.js";

describe("makeTimeline", () => {
  it("has one row for each device, with its steps", () => {
    const rows = makeTimeline(exampleRun).rows;

    expect(
      rows.map((row) => [row.name, row.steps.map((step) => step.step.planned.number)]),
    ).toEqual([
      ["arm-2", [1, 3]],
      ["inspection-1", [2]],
    ]);
  });

  it("puts a transport in the row of its vehicle when the vehicle is known", () => {
    const rows = makeTimeline(exampleRunWithVehicles).rows;

    expect(
      rows.map((row) => [row.name, row.steps.map((step) => step.step.planned.number)]),
    ).toEqual([
      ["arm-2", [4]],
      ["arm-1", [2]],
      ["fleet-1", [5]],
      ["vehicle-1", [1, 3]],
      ["vehicle-2", []],
    ]);
  });

  it("has a box with the plan and the actual time, also when the plan has no duration", () => {
    const vehicle = makeTimeline(exampleRunWithVehicles).rows[3];

    expect(vehicle?.steps[0]?.planned.width).toBe(0);
    expect(vehicle?.steps[0]?.box.left).toBeCloseTo((2 / 60) * 100);
    expect(vehicle?.steps[0]?.box.width).toBeCloseTo((1 / 60) * 100);
    // The plan is from 19 to 40 seconds, and the vehicle drives from 20 to 50 seconds.
    expect(vehicle?.steps[1]?.box.left).toBeCloseTo((19 / 60) * 100);
    expect(vehicle?.steps[1]?.box.width).toBeCloseTo((31 / 60) * 100);
  });

  it("puts the plan and the actual run on the same axis", () => {
    // The plan ends at 56 seconds, so the axis has 60 seconds.
    const [arm, machine] = makeTimeline(exampleRun).rows;

    expect(arm?.steps[0]?.planned).toEqual({ left: (2 / 60) * 100, width: (17 / 60) * 100 });
    expect(arm?.steps[0]?.actual).toEqual({ left: (2 / 60) * 100, width: (13.5 / 60) * 100 });
    expect(arm?.steps[1]?.actual).toBeUndefined();
    // The active step ends at the clock of the run.
    expect(machine?.steps[0]?.actual).toEqual({ left: (16 / 60) * 100, width: (14 / 60) * 100 });
  });

  it("marks the time now only during the run", () => {
    expect(makeTimeline(exampleRun).now).toBe(50);
    expect(makeTimeline({ ...exampleRun, state: "DONE", endedAt: 50 }).now).toBeUndefined();
    expect(makeTimeline({ ...exampleRun, state: "WAITING", startedAt: null }).now).toBeUndefined();
  });

  it("marks each new plan, and each time without a new plan", () => {
    const marks = makeTimeline({
      ...exampleRun,
      plans: [
        { number: 1, reason: "First plan", madeAt: 0 },
        { number: 2, reason: "The part B2 arrived.", madeAt: 30 },
      ],
      missedPlans: [{ time: 15, reason: "The search needed more than 2 seconds." }],
    }).marks;

    expect(marks).toEqual([
      { time: 0, left: 0, level: 0, plan: 1, reason: "First plan" },
      {
        time: 15,
        left: 25,
        level: 0,
        plan: undefined,
        reason: "The search needed more than 2 seconds.",
      },
      { time: 30, left: 50, level: 0, plan: 2, reason: "The part B2 arrived." },
    ]);
  });

  it("marks a problem in the row of its device, with the additional time until now", () => {
    const problem: Problem = {
      number: 1,
      device: "inspection-1",
      kind: "slow",
      seconds: 180,
      reportedAt: 15,
      startedAt: null,
      state: "waiting",
    };
    const started: Problem = { ...problem, number: 2, startedAt: 24, state: "active" };
    const ended: Problem = { ...problem, number: 3, seconds: 3, startedAt: 18, state: "ended" };

    const [arm, machine] = makeTimeline(exampleRun, [problem, started, ended]).rows;

    expect(arm?.problems).toEqual([]);
    expect(machine?.problems).toEqual([
      { problem, left: 25, delay: undefined },
      // The clock of the run is at 30 seconds, and the axis has 60 seconds.
      { problem: started, left: 25, delay: { left: 40, width: 10 } },
      { problem: ended, left: 25, delay: { left: 30, width: 5 } },
    ]);
  });

  it("puts marks that are near each other on different levels", () => {
    const madeAt = [10, 10.5, 11, 40];
    const plans = madeAt.map((time, index) => ({ number: index + 1, reason: "", madeAt: time }));

    const marks = makeTimeline({ ...exampleRun, plans }).marks;

    expect(marks.map((mark) => mark.level)).toEqual([0, 1, 2, 0]);
  });

  it("has a readable number of times on the axis", () => {
    expect(makeTimeline(exampleRun).ticks.map((tick) => tick.time)).toEqual([
      0, 10, 20, 30, 40, 50, 60,
    ]);
    expect(makeTimeline({ ...exampleRun, time: 1100 }).ticks.map((tick) => tick.time)).toEqual([
      0, 300, 600, 900, 1200,
    ]);
  });

  it("gets longer when a run is late", () => {
    const late = makeTimeline({ ...exampleRun, time: 75 });

    expect(late.ticks.at(-1)?.time).toBe(80);
    expect(late.now).toBeLessThan(100);
  });
});
