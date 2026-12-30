import { readFileSync } from "node:fs";

import { expect, test } from "vitest";

import { productVersion } from "./index.js";

test("the version is the text of the version file", () => {
  const file = new URL("../../../VERSION", import.meta.url);
  const expected = readFileSync(file, "utf8").trim();

  expect(productVersion).toBe(expected);
});
