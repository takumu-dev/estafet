import { readFileSync } from "node:fs";

import { expect, test } from "vitest";

import { readSettings } from "./run-file.js";

const example = readFileSync(
  new URL("../../../api/run-file/example.json", import.meta.url),
  "utf8",
);

test("the times of the inspection programs come from the run file", () => {
  expect(readSettings(example, "inspection-1")).toEqual({
    kind: "settings",
    run: "20261226-120000-example",
    durations: new Map([[1, 20]]),
  });
});

test("the machine can have an other type, and then has the programs of this type", () => {
  const text = example
    .replaceAll('"inspection"', '"quality-check"')
    .replace('"programs": [', '$&{ "machine_type": "wash", "number": 2, "duration": 60 }, ');

  expect(readSettings(text, "inspection-1")).toMatchObject({ durations: new Map([[1, 20]]) });
});

test.each([
  [example, "wash-1", "The run has no machine wash-1."],
  ["{", "inspection-1", "The run file is not JSON"],
  ['{"run": "a"}', "inspection-1", "machines"],
])("a run file that cannot be used gives the reason", (text, machine, reason) => {
  const settings = readSettings(text, machine);

  expect(settings.kind === "not_valid" && settings.message).toContain(reason);
});
