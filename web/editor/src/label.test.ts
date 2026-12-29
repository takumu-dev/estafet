import { describe, expect, it } from "vitest";
import type { Point, Shape } from "./editor-source.js";
import { labelOf, topOf } from "./label.js";

function box(left: number, front: number, right: number, back: number): Point[] {
  return [
    { x: left, y: front },
    { x: right, y: front },
    { x: right, y: back },
    { x: left, y: back },
  ];
}

function shape(...outlines: Point[][]): Shape {
  return { path: "$", outlines, entrance: [], places: [], reach: null };
}

describe("the name of an object", () => {
  it("is in the center of the largest part", () => {
    const { center } = labelOf(shape(box(0, 0, 1, 1), box(2, 0, 6, 2)), 0, false);
    expect(center).toEqual({ x: 4, y: 1 });
  });

  it.each([
    [0, 0],
    [90, 90],
    [180, 0],
    [270, 90],
    [200, 20],
    [135, -45],
  ])("is along a wide object with a turn of %i, and never upside down", (turn, angle) => {
    expect(labelOf(shape(box(0, 0, 4, 1)), turn, false).angle).toBe(angle);
    expect(labelOf(shape(box(0, 0, 1, 4)), turn + 90, false).angle).toBe(angle);
  });

  it("is horizontal in an object with equal sides", () => {
    expect(labelOf(shape(box(0, 0, 1, 1.1)), 45, false).angle).toBe(0);
    expect(labelOf(undefined, 90, false)).toEqual({ center: { x: 0, y: 0 }, angle: 0 });
  });

  it("does not cover the places of a row", () => {
    const label = labelOf(shape(box(-0.1, -0.12, 0.1, 0.12)), 90, true);
    expect(label.center.y).toBeLessThan(0);
    expect(label.angle).toBe(90);
  });
});

it("knows how high a turned object is on the plan", () => {
  const wide = shape(box(-1, -2, 3, 5));
  expect([0, 90, 180, 270].map((turn) => Math.round(topOf(wide, turn)))).toEqual([5, 3, 2, 1]);
  expect(topOf(undefined, 0)).toBe(0);
});
