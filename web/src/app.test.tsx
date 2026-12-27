// @vitest-environment jsdom
import { cleanup, render, screen, within } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { App } from "./app.js";
import { RunPage } from "./components/run-page.js";
import { exampleRun, exampleRunWithStorage, exampleRunWithVehicles } from "./example-run.js";
import type { Step } from "./run.js";
import type { RunSource } from "./run-source.js";

afterEach(cleanup);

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

    render(<App source={source} />);

    expect(screen.getByRole("status").textContent).toBe("The page connects to the scheduler.");
    expect(await screen.findByLabelText("Clock of the run")).toHaveProperty("textContent", "0:30");
    expect(screen.queryByRole("status")).toBeNull();
  });

  it("shows when each step starts and ends", () => {
    render(<RunPage run={exampleRun} isConnected />);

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
    render(<RunPage run={exampleRun} isConnected />);

    const devices = within(screen.getByRole("region", { name: "Devices" }));
    expect(devices.getAllByRole("term").map((name) => name.textContent)).toEqual([
      "arm-2 Ostrimek T6",
      "inspection-1 Okulavo S2",
    ]);
  });

  it("shows where the vehicles are, and when they arrive", () => {
    render(<RunPage run={exampleRunWithVehicles} isConnected />);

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
    render(<RunPage run={{ ...exampleRunWithVehicles, steps }} isConnected />);

    const vehicles = within(screen.getByRole("region", { name: "Vehicles" }));
    expect(vehicles.getAllByRole("term")[0]?.textContent).toBe(
      "vehicle-1 Trolvanti V1On the way to inspection-dock-1, for B1",
    );
  });

  it("shows the tasks of a transport with the vehicle and the expected end", () => {
    render(<RunPage run={exampleRunWithVehicles} isConnected />);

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
    render(<RunPage run={exampleRunWithStorage} isConnected />);

    const devices = within(screen.getByRole("region", { name: "Devices" }));
    expect(devices.getAllByRole("term")[0]?.textContent).toBe("storage-robot-1 Stavrack H20");
    const rows = within(screen.getByRole("table")).getAllByRole("row").slice(1).map(readCells);
    expect(rows.map((cells) => cells[3])).toEqual([
      "Retrieve from storage-1-2 to storage-out",
      "Store from storage-in in storage-2-3",
    ]);
  });

  it("has no list of vehicles in a factory without vehicles", () => {
    render(<RunPage run={exampleRun} isConnected />);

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
      />,
    );

    expect(screen.getByRole("alert").textContent).toBe(
      "The run failed at inspection-1. The part B1 is not in the machine.",
    );
  });

  it("tells when there is no connection, and keeps the last state", () => {
    render(<RunPage run={exampleRun} isConnected={false} />);

    expect(screen.getByRole("status").textContent).toContain("no connection to the scheduler");
    expect(screen.getByRole("table")).toBeTruthy();
  });
});

function readCells(row: HTMLElement): (string | null)[] {
  return within(row)
    .getAllByRole("cell")
    .map((cell) => cell.textContent);
}
