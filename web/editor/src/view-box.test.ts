import { expect, it } from "vitest";
import { exampleFactory } from "./example-factory.js";
import { metersPerPixel, viewBoxOf, wholeMeters } from "./view-box.js";

it("shows all objects with some space around them, in whole metres", () => {
  // The positions go from -0.65 to 0.7, and from 0 to 4.6.
  expect(viewBoxOf(exampleFactory)).toEqual({ left: -2, bottom: -1, width: 4, height: 7 });
});

it("knows the size of a pixel when the frame is wider than the plan, and when it is higher", () => {
  const view = { left: 0, bottom: 0, width: 4, height: 7 };
  expect(metersPerPixel(view, { width: 4000, height: 700 })).toBe(0.01);
  expect(metersPerPixel(view, { width: 400, height: 7000 })).toBe(0.01);
});

it("has a line for each metre", () => {
  expect(wholeMeters(-2, 4)).toEqual([-2, -1, 0, 1, 2]);
});
