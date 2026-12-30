import { mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

import { afterEach, beforeEach, expect, test } from "vitest";

import { readSettingsFile } from "./index.js";

let folder: string;

beforeEach(() => {
  folder = mkdtempSync(join(tmpdir(), "run-file-"));
});

afterEach(() => {
  rmSync(folder, { recursive: true });
});

test("a program gets the text of the run file and the name of its device", () => {
  const path = join(folder, "run.json");
  writeFileSync(path, '{"run": "run-7"}');

  const settings = readSettingsFile(path, "robot", (text, device) => ({ text, device }));

  expect(settings).toEqual({ text: '{"run": "run-7"}', device: "robot" });
});

test("a run file that is not there gives the reason", () => {
  const settings = readSettingsFile(join(folder, "other.json"), "robot", () => "settings");

  expect(settings).toMatchObject({
    kind: "not_valid",
    message: expect.stringContaining("The run file cannot be read: ") as string,
  });
});
