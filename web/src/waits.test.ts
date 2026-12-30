import { describe, expect, it } from "vitest";
import { exampleRunWithTimeLimit } from "./example-run.js";
import type { Run, Step } from "./run.js";
import { findWaits, type Wait } from "./waits.js";

describe("findWaits", () => {
  it("measures the time between the two processes of each part", () => {
    const [group] = findWaits(exampleRunWithTimeLimit);

    expect(group?.limit.after).toBe("cnc");
    expect(group?.waits).toEqual([
      { part: "B1", number: 1, planned: 60, actual: 70, isActive: false, result: "GOOD" },
      // This part waits since 210 seconds, and the clock shows 700 seconds.
      { part: "B2", number: 4, planned: 460, actual: 490, isActive: true, result: "LATE" },
      { part: "B3", number: 6, planned: 200, actual: undefined, isActive: false, result: "GOOD" },
    ]);
  });

  it.each([
    [690, "GOOD"],
    [690.5, "LATE"],
    [810, "LATE"],
    [810.5, "TOO_LONG"],
  ])("compares the wait with the limits of the run at %d seconds", (time, result) => {
    expect(waitOf("B2", { ...exampleRunWithTimeLimit, time })?.result).toBe(result);
  });

  it("stops the time at the end of the run", () => {
    const run = { ...exampleRunWithTimeLimit, time: 900, endedAt: 710 };

    expect(waitOf("B2", run)).toMatchObject({ actual: 500, isActive: false });
  });

  it("does not measure over a different process between the two", () => {
    const steps = exampleRunWithTimeLimit.steps.map((step): Step =>
      step.planned.number === 2
        ? { ...step, planned: { ...step.planned, device: "inspection-1", task: "PROCESS" } }
        : step,
    );

    expect(waitOf("B1", { ...exampleRunWithTimeLimit, steps })).toBeUndefined();
  });

  it("measures each wait of a part that goes two times through the machines", () => {
    const [cut, , wash] = exampleRunWithTimeLimit.steps;
    if (!cut || !wash) {
      throw new Error("The example has no steps.");
    }
    const again = [cut, wash].map((step, index): Step => ({
      ...step,
      planned: { ...step.planned, number: 8 + index, start: 2000 + index, end: 2000 + index },
    }));

    const [group] = findWaits({
      ...exampleRunWithTimeLimit,
      steps: [...exampleRunWithTimeLimit.steps, ...again],
    });

    expect(group?.waits.filter(({ part }) => part === "B1").map(({ number }) => number)).toEqual([
      1, 8,
    ]);
  });

  it("keeps the wait of a rejected part, which has no wash in the new plan", () => {
    const rejected = reject("B2", 810.5);

    expect(waitOf("B2", rejected)).toEqual({
      part: "B2",
      number: 4,
      planned: undefined,
      actual: 600.5,
      isActive: false,
      result: "TOO_LONG",
    });
  });

  it("shows no wait of a part that has a different reason for its rejection", () => {
    expect(waitOf("B2", reject("B2", 210))).toBeUndefined();
  });

  it.each([
    // The first process is complete before the new plan.
    [300, 210, 450],
    // It is active, so the plan expects 100 seconds from its start at 105 seconds.
    [150, 210, 455],
  ])(
    "measures the planned time from what the plan at %d seconds knew",
    (madeAt, endedAt, planned) => {
      const run = {
        ...exampleRunWithTimeLimit,
        plans: [...exampleRunWithTimeLimit.plans, { number: 2, reason: "Late", madeAt }],
        steps: exampleRunWithTimeLimit.steps.map((step): Step => {
          switch (step.planned.number) {
            case 4:
              return { ...step, startedAt: 105, endedAt };
            case 5:
              return { ...step, plan: 2 };
            default:
              return step;
          }
        }),
      };

      expect(waitOf("B2", run)?.planned).toBe(planned);
    },
  );

  it("finds nothing in a run without time limits", () => {
    expect(findWaits({ ...exampleRunWithTimeLimit, timeLimits: [] })).toEqual([]);
  });
});

/** The run after the new plan, which has no wash for the rejected part. */
function reject(name: string, time: number): Run {
  return {
    ...exampleRunWithTimeLimit,
    time: 900,
    steps: exampleRunWithTimeLimit.steps.filter(
      ({ state, planned }) => planned.part !== name || state === "DONE",
    ),
    parts: exampleRunWithTimeLimit.parts.map((part) =>
      part.name === name ? { ...part, rejection: { time, reason: "It is not good." } } : part,
    ),
  };
}

function waitOf(name: string, run: Run): Wait | undefined {
  return findWaits(run)[0]?.waits.find(({ part }) => part === name);
}
