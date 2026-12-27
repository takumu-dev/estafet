import { expect, test } from "vitest";

import { exampleText } from "./example.test-data.js";
import { readSettings } from "./run-file.js";

test("the docks, the vehicles and the planned times come from the run file", () => {
  const settings = readSettings(exampleText, "fleet-1");

  expect(settings).toMatchObject({
    kind: "settings",
    run: "20261226-120000-example",
    vendors: new Map([
      ["vehicle-1", "Trolvanti"],
      ["vehicle-2", "Trolvanti"],
    ]),
    fleet: { planned: { fixed: 6, perMeter: 1.8 } },
  });
  const fleet = settings.kind === "settings" ? settings.fleet : undefined;
  expect(fleet?.docks.map(({ name, area }) => [name, area])).toEqual([
    ["inspection-dock-1", "inspection"],
    ["inspection-dock-2", "inspection"],
    ["machining-dock-1", "machining"],
    ["machining-dock-2", "machining"],
  ]);
  expect(fleet?.vehicles.get("vehicle-1")).toMatchObject({
    name: "machining-dock-1",
    position: { x: -0.35, y: 3.35 },
  });
});

/** An object where a vehicle must be before it can drive into the first inspection dock. */
const boxBeforeDock = '{ "name": "box", "corners": [[3.5, -1.4], [3.8, -1.4], [3.8, -1.2]] }';

test.each([
  [exampleText, "fleet-7", "The run has no fleet manager fleet-7."],
  [
    exampleText.replace('"start": "machining-dock-1"', '"start": "moon"'),
    "fleet-1",
    "The run has no dock moon.",
  ],
  [
    exampleText.replace('"name": "machining-dock-1", "approach_x"', '"name": "moon", "approach_x"'),
    "fleet-1",
    "The run has no place for the dock moon.",
  ],
  [
    exampleText.replace('"obstacles": [', `"obstacles": [${boxBeforeDock},`),
    "fleet-1",
    "The vehicles have no way from the dock inspection-dock-1 to the dock machining-dock-1.",
  ],
  ["{", "fleet-1", "The run file is not JSON"],
  ['{"run": "a"}', "fleet-1", "places"],
])("a run file that cannot be used gives the reason", (text, manager, reason) => {
  const settings = readSettings(text, manager);

  expect(settings.kind === "not_valid" && settings.message).toContain(reason);
});
