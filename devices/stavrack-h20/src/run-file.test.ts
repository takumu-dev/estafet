import { readFileSync } from "node:fs";

import { expect, test } from "vitest";

import { readSettings } from "./run-file.js";

const example = readFileSync(
  new URL("../../../api/run-file/example-with-storage.json", import.meta.url),
  "utf8",
);

test("the rack and the positions of its places come from the run file", () => {
  const settings = readSettings(example, "storage-robot-1");

  if (settings.kind === "not_valid") {
    throw new Error(settings.message);
  }
  expect(settings).toMatchObject({
    run: "20261226-120000-storage",
    plannedMove: 14,
    rack: { incoming: "storage-in", outgoing: "storage-out" },
  });
  expect(settings.rack.cells).toHaveLength(6);
  expect(settings.rack.cells[5]).toEqual({ place: "storage-2-3", row: 2, column: 3 });
  // Seen from the transfer places, the third column is at the right side of the middle.
  const cell = settings.positions.get("storage-2-3");
  expect(cell?.along).toBeCloseTo(0.16, 4);
  expect(cell?.surface).toBe(0.52);
  expect(cell?.reach).toBeCloseTo(0.22, 4);
  const incoming = settings.positions.get("storage-in");
  expect(incoming?.along).toBeCloseTo(-0.16, 4);
  expect(incoming?.reach).toBeCloseTo(-0.22, 4);
});

test("the positions follow the turn of the rack", () => {
  const settings = readSettings(
    JSON.stringify({
      run: "run-7",
      places: [
        { name: "in", x: 1.1, y: 1.8, z: 0.45 },
        { name: "out", x: 0.9, y: 1.8, z: 0.45 },
        { name: "cell", x: 1.3, y: 2.2, z: 0.3 },
      ],
      storage_robots: [
        {
          name: "robot",
          x: 1,
          y: 2,
          // The cells are in the direction of y, so x goes to the right.
          turn: Math.PI / 2,
          incoming: "in",
          outgoing: "out",
          cells: [{ place: "cell", row: 1, column: 1 }],
          planned_move: 9,
        },
      ],
    }),
    "robot",
  );

  const cell = settings.kind === "settings" ? settings.positions.get("cell") : undefined;
  expect(cell?.along).toBeCloseTo(0.3);
  expect(cell?.reach).toBeCloseTo(0.2);
});

test.each([
  [example, "storage-robot-9", "The run has no storage robot storage-robot-9."],
  ["{", "storage-robot-1", "The run file is not JSON"],
  ['{"run": "a"}', "storage-robot-1", "storage_robots"],
  [
    example.replace('"name": "storage-1-1"', '"name": "other"'),
    "storage-robot-1",
    "The run has no place storage-1-1.",
  ],
])("a run file that cannot be used gives the reason", (text, robot, reason) => {
  const settings = readSettings(text, robot);

  expect(settings.kind === "not_valid" && settings.message).toContain(reason);
});
