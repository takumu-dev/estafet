// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { App } from "./app.js";
import { RunPage } from "./components/run-page.js";
import {
  exampleRun,
  exampleRunWithSpareParts,
  exampleRunWithStorage,
  exampleRunWithTimeLimit,
  exampleRunWithVehicles,
} from "./example-run.js";
import type { Run, Step } from "./run.js";
import type { Release, RunControls, RunSource } from "./run-source.js";

afterEach(cleanup);

/** For the tests that release no part. */
const noControls: RunControls = {
  releasePart: () => Promise.resolve({ kind: "failed" }),
};

describe("the page", () => {
  it("shows the run after the connection", async () => {
    const source: RunSource = {
      readRun: () => Promise.resolve(exampleRun),
      async watchChanges(onChange, signal) {
        await onChange();
        await new Promise((resolve) => {
          signal.addEventListener("abort", resolve);
        });
      },
    };

    render(<App source={source} controls={noControls} />);

    expect(screen.getByRole("status").textContent).toBe("The page connects to the scheduler.");
    expect(await screen.findByLabelText("Clock of the run")).toHaveProperty("textContent", "0:30");
    expect(screen.queryByText("The page connects to the scheduler.")).toBeNull();
  });

  it("shows when each step starts and ends", () => {
    render(<RunPage run={exampleRun} isConnected controls={noControls} />);

    const rows = within(screen.getByRole("table")).getAllByRole("row");
    expect(rows.slice(1).map(readCells)).toEqual([
      // prettier-ignore
      ["1", "B1", "arm-2", "Move from waiting-1 to inspection-1", "✓Done", "0:02 to 0:19", "0:02", "0:15", "13.5 s"],
      ["2", "B1", "inspection-1", "Do program 1", "▶Running", "0:19 to 0:39", "0:16", "", ""],
      // prettier-ignore
      ["3", "B1", "arm-2", "Move from inspection-1 to waiting-1", "○Planned", "0:39 to 0:56", "", "", ""],
    ]);
  });

  it("shows which product each device is", () => {
    render(<RunPage run={exampleRun} isConnected controls={noControls} />);

    const devices = within(screen.getByRole("region", { name: "Devices" }));
    expect(devices.getAllByRole("term").map((name) => name.textContent)).toEqual([
      "arm-2 Ostrimek T6",
      "inspection-1 Okulavo S2",
    ]);
  });

  it("shows where the vehicles are, and when they arrive", () => {
    render(<RunPage run={exampleRunWithVehicles} isConnected controls={noControls} />);

    const vehicles = within(screen.getByRole("region", { name: "Vehicles" }));
    expect(vehicles.getAllByRole("term").map((vehicle) => vehicle.textContent)).toEqual([
      "vehicle-1 Trolvanti V1To inspection-dock-1, for B1, arrives at 0:52",
      "vehicle-2 Trolvanti V1At inspection-dock-2, free",
    ]);
  });

  it("shows a vehicle on its way, but no arrival, after a failed trip", () => {
    const steps = exampleRunWithVehicles.steps.map((step): Step =>
      step.planned.task === "DRIVE" ? { ...step, state: "FAILED" } : step,
    );
    render(
      <RunPage run={{ ...exampleRunWithVehicles, steps }} isConnected controls={noControls} />,
    );

    const vehicles = within(screen.getByRole("region", { name: "Vehicles" }));
    expect(vehicles.getAllByRole("term")[0]?.textContent).toBe(
      "vehicle-1 Trolvanti V1On the way to inspection-dock-1, for B1",
    );
  });

  it("shows the tasks of a transport with the vehicle and the expected end", () => {
    render(<RunPage run={exampleRunWithVehicles} isConnected controls={noControls} />);

    const rows = within(screen.getByRole("table")).getAllByRole("row").slice(1).map(readCells);
    expect(rows.map((cells) => cells[3])).toEqual([
      "Bring vehicle-1 to machining",
      "Move from cnc-1 to the vehicle",
      "Drive vehicle-1 to inspection",
      "Move from the vehicle to inspection-1",
      "Release the vehicle",
    ]);
    expect(rows[2]?.[7]).toBe("expected 0:52");
  });

  it("shows the storage robot with its cells", () => {
    render(<RunPage run={exampleRunWithStorage} isConnected controls={noControls} />);

    const devices = within(screen.getByRole("region", { name: "Devices" }));
    expect(devices.getAllByRole("term")[0]?.textContent).toBe("storage-robot-1 Stavrack H20");
    const rows = within(screen.getByRole("table")).getAllByRole("row").slice(1).map(readCells);
    expect(rows.map((cells) => cells[3])).toEqual([
      "Retrieve from storage-1-2 to storage-out",
      "Store from storage-in in storage-2-3",
    ]);
  });

  it("has no list of vehicles in a factory without vehicles", () => {
    render(<RunPage run={exampleRun} isConnected controls={noControls} />);

    expect(screen.queryByRole("region", { name: "Vehicles" })).toBeNull();
  });

  it("shows the device and the reason when the run fails", () => {
    render(
      <RunPage
        run={{
          ...exampleRun,
          state: "FAILED",
          endedAt: 31,
          error: { device: "inspection-1", reason: "The part B1 is not in the machine." },
        }}
        isConnected
        controls={noControls}
      />,
    );

    expect(screen.getByRole("alert").textContent).toBe(
      "The run failed at inspection-1. The part B1 is not in the machine.",
    );
  });

  it("shows each new plan with its reason, and the newest one first", () => {
    const run: Run = {
      ...exampleRun,
      plans: [
        { number: 1, reason: "First plan", madeAt: 2 },
        { number: 2, reason: "The part B1 is late at inspection-1.", madeAt: 28 },
      ],
      missedPlans: [{ time: 20, reason: "The search needed more than 2 seconds." }],
    };
    render(<RunPage run={run} isConnected controls={noControls} />);

    const plans = within(screen.getByRole("region", { name: "Plans" }));
    expect(plans.getAllByRole("listitem").map((plan) => plan.textContent)).toEqual([
      "2The part B1 is late at inspection-1.0:28",
      "–No new plan, so the old one continued. The search needed more than 2 seconds.0:20",
      "1First plan0:02",
    ]);
    const timeline = within(screen.getByRole("region", { name: "Timeline" }));
    expect(
      timeline.getByRole("img", { name: "Plan 2 at 0:28: The part B1 is late at inspection-1." }),
    ).toBeTruthy();
  });

  it("shows the time between two processes with the limits of the scenario", () => {
    render(<RunPage run={exampleRunWithTimeLimit} isConnected controls={noControls} />);

    const waits = screen.getByRole("region", { name: "Time from cnc to wash" });
    expect(waits.textContent).toContain("planned 8:00");
    expect(waits.textContent).toContain("maximum 10:00");
    expect(
      within(within(waits).getByRole("list", { name: "From cnc to wash" }))
        .getAllByRole("listitem")
        .map((wait) => wait.textContent),
    ).toEqual(["B11:10✓Good", "B28:10!Waits now. Over the planned limit", "B33:20○Planned"]);
  });

  it("shows the state and the place of each part, and why a part is rejected", () => {
    render(<RunPage run={exampleRunWithSpareParts} isConnected controls={noControls} />);

    const parts = within(screen.getByRole("region", { name: "Parts" }));
    expect(parts.getAllByRole("term").map((part) => part.textContent)).toEqual([
      "B1 type B",
      "B2 type B",
      "A1 type AIt waited too long between cnc and wash.",
    ]);
    expect(parts.getAllByRole("definition").map((part) => part.textContent)).toEqual([
      "▶In processinspection-1",
      "○Spare partwaiting-2",
      "✕Rejectedreject-1",
    ]);
  });

  it.each<[Release, string]>([
    [{ kind: "released", part: "B2" }, "The part B2 comes into the run."],
    [
      { kind: "refused", reason: "There is no spare part of the type B." },
      "There is no spare part of the type B.",
    ],
  ])("releases a spare part of the type, and shows the answer", async (release, text) => {
    const releasePart = vi.fn(() => Promise.resolve(release));
    render(<RunPage run={exampleRunWithSpareParts} isConnected controls={{ releasePart }} />);

    fireEvent.click(screen.getByRole("button", { name: "Add part B 1 left" }));

    // A second click before the answer must not release one more part.
    expect(screen.getByRole("button", { name: "Add part B 1 left" })).toHaveProperty(
      "disabled",
      true,
    );
    expect(await screen.findByText(text)).toBeTruthy();
    expect(releasePart.mock.calls).toEqual([["B"]]);
  });

  it("tells when the scheduler gives no correct answer to a release", async () => {
    render(<RunPage run={exampleRunWithSpareParts} isConnected controls={noControls} />);

    fireEvent.click(screen.getByRole("button", { name: "Add part B 1 left" }));

    expect(await screen.findByText(/gave no correct answer/)).toBeTruthy();
  });

  it.each<[string, Partial<Run>, boolean]>([
    ["before the run", { state: "WAITING" }, true],
    ["after the run", { state: "DONE" }, true],
    ["without a connection", {}, false],
  ])("releases no part %s", (_, change, isConnected) => {
    const run = { ...exampleRunWithSpareParts, ...change };
    render(<RunPage run={run} isConnected={isConnected} controls={noControls} />);

    const buttons = screen.getAllByRole("button");
    expect(buttons.map((button) => button.textContent)).toEqual([
      "Add part A 0 left",
      "Add part B 1 left",
    ]);
    expect(buttons.every((button) => button.hasAttribute("disabled"))).toBe(true);
  });

  it("tells when there is no connection, and keeps the last state", () => {
    render(<RunPage run={exampleRun} isConnected={false} controls={noControls} />);

    expect(screen.getByText(/There is no connection to the scheduler/)).toBeTruthy();
    expect(screen.getByRole("table")).toBeTruthy();
  });
});

function readCells(row: HTMLElement): (string | null)[] {
  return within(row)
    .getAllByRole("cell")
    .map((cell) => cell.textContent);
}
