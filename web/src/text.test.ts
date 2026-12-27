import { expect, test } from "vitest";

import { formatDuration } from "./text.js";

test.each([
  [10, 23.42, "13.4 s"],
  [47.8, 47.76, "0.0 s"],
])("the time from %d to %d is %s", (from, to, text) => {
  expect(formatDuration(from, to)).toBe(text);
});
