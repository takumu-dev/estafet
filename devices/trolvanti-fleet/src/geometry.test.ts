import { expect, test } from "vitest";

import { distanceBetweenLines, distanceToPolygon, lengthOf, pointsAround } from "./geometry.js";

const at = (x: number, y: number): { x: number; y: number } => ({ x, y });
const square = [at(0, 0), at(2, 0), at(2, 2), at(0, 2)];

test("the length of a line is the sum of its parts", () => {
  expect(lengthOf([at(0, 0), at(3, 4), at(3, 6)])).toBe(7);
  expect(lengthOf([at(1, 1)])).toBe(0);
});

test.each([
  ["cross", [at(0, 0), at(2, 2)], [at(0, 2), at(2, 0)], 0],
  ["are parallel", [at(0, 0), at(2, 0)], [at(1, 3), at(5, 3)], 3],
  ["end near each other", [at(0, 0), at(1, 0)], [at(4, 4), at(9, 9)], 5],
  ["have more than two points", [at(0, 0), at(1, 0), at(1, 5)], [at(3, 4)], 2],
])("the distance between two lines that %s is correct", (_, one, other, expected) => {
  expect(distanceBetweenLines(one, other)).toBeCloseTo(expected);
  expect(distanceBetweenLines(other, one)).toBeCloseTo(expected);
});

test.each([
  ["outside", at(3, 1), at(5, 1), 1],
  ["near a corner", at(5, 6), at(9, 9), 5],
  ["through the area", at(-1, 1), at(3, 1), 0],
  ["inside", at(1, 1), at(1, 1.5), 0],
])("the distance from a line to an area is correct for a line %s", (_, a, b, expected) => {
  expect(distanceToPolygon(a, b, square)).toBeCloseTo(expected);
});

test("the lines between the points around a center stay outside of the circle", () => {
  const points = pointsAround(at(1, 1), 0.5);

  for (const [index, point] of points.entries()) {
    const next = points[(index + 1) % points.length] ?? point;
    expect(distanceBetweenLines([point, next], [at(1, 1)])).toBeGreaterThanOrEqual(0.5);
  }
});
