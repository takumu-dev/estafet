import { describe, expect, it } from "vitest";
import { exampleRun } from "./example-run.js";
import { makeTimeline } from "./timeline.js";

describe("makeTimeline", () => {
  it("has one row for each device, with its steps", () => {
    const rows = makeTimeline(exampleRun).rows;

    expect(
      rows.map((row) => [row.device, row.steps.map((step) => step.step.planned.number)]),
    ).toEqual([
      ["arm-2", [1, 3]],
      ["inspection-1", [2]],
    ]);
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
