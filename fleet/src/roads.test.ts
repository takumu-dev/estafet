import { expect, test } from "vitest";

import { dockNamed, exampleFleet, exampleObstacles, vehicleSize } from "./example.test-data.js";
import { distance, distanceToPolygon, type Point } from "./geometry.js";
import { type Dock, Roads } from "./roads.js";

const settings = exampleFleet();
const { roads, docks } = settings;
const radius = Math.hypot(vehicleSize.length, vehicleSize.width) / 2;
const everyWay = docks.flatMap((from) =>
  docks
    .filter((to) => to !== from)
    .map((to): [string, Dock, Dock] => [`${from.name} to ${to.name}`, from, to]),
);

test.each(everyWay)("the path from %s leaves the dock back and enters forward", (_, from, to) => {
  const points = roads.find(from, to)?.points ?? [];

  expect(points.slice(0, 2)).toEqual([from.position, from.approach]);
  expect(points.slice(-2)).toEqual([to.approach, to.position]);
});

test.each(everyWay)("a vehicle can turn at each point of the path from %s", (_, from, to) => {
  const middle = roads.find(from, to)?.points.slice(1, -1) ?? [];

  expect(middle.length).toBeGreaterThan(1);
  for (const [index, point] of middle.entries()) {
    const next = middle[index + 1] ?? point;
    for (const obstacle of exampleObstacles()) {
      expect(distanceToPolygon(point, next, obstacle)).toBeGreaterThan(radius);
    }
  }
});

function dockAt(name: string, x: number, y: number, turn: number): Dock {
  const position = { x, y };
  const approach = { x: x - 0.63 * Math.cos(turn), y: y - 0.63 * Math.sin(turn) };
  return { name, area: name, position, turn, approach };
}

const left = dockAt("left", -3, 0, Math.PI);
const right = dockAt("right", 3, 0, 0);

function wall(from: Point, to: Point): Point[] {
  return [from, { x: to.x, y: from.y }, to, { x: from.x, y: to.y }];
}

test("a path without objects is straight", () => {
  const way = new Roads([], [left, right], vehicleSize).find(left, right);

  expect(way?.points).toEqual([left.position, left.approach, right.approach, right.position]);
  expect(way?.length).toBeCloseTo(6);
});

test("the path goes around the nearer end of an object", () => {
  const obstacle = wall({ x: -0.1, y: -3 }, { x: 0.1, y: 1 });

  const way = new Roads([obstacle], [left, right], vehicleSize).find(left, right);

  const highest = Math.max(...(way?.points.map(({ y }) => y) ?? []));
  expect(highest).toBeGreaterThan(1 + radius);
  expect(highest).toBeLessThan(1.6);
});

test("there is no path out of a closed room", () => {
  const room = [
    wall({ x: 1, y: -2 }, { x: 1.2, y: 2 }),
    wall({ x: 5, y: -2 }, { x: 5.2, y: 2 }),
    wall({ x: 1, y: -2.2 }, { x: 5.2, y: -2 }),
    wall({ x: 1, y: 2 }, { x: 5.2, y: 2.2 }),
  ];

  expect(new Roads(room, [left, right], vehicleSize).find(left, right)).toBeUndefined();
});

test("there is no second path when the first one is in the way", () => {
  const [one, two] = [
    dockNamed(settings, "machining-dock-1"),
    dockNamed(settings, "inspection-dock-2"),
  ];
  const first = roads.find(one, two);
  const otherStart = dockNamed(settings, "inspection-dock-1");
  const otherEnd = dockNamed(settings, "machining-dock-2");
  if (first === undefined) {
    throw new Error("There is no first path.");
  }

  const second = roads.find(otherStart, otherEnd, [first]);

  expect(second).toBeUndefined();
  expect(roads.find(otherStart, otherEnd)).toBeDefined();
  expect(roads.areNear(first, first)).toBe(true);
});

test("a path that stays away from others can be longer", () => {
  const free = new Roads([], [left, right], vehicleSize);
  const other = {
    points: [
      { x: 0, y: -1 },
      { x: 0, y: 1 },
    ],
    length: 2,
  };

  const way = free.find(left, right, [other]);

  expect(way?.length).toBeGreaterThan(6);
  expect(way && free.areNear(way, other)).toBe(false);
});

test("the path to the same dock has no length", () => {
  expect(roads.find(left, left)).toEqual({ points: [left.position], length: 0 });
});

test("the docks of one area are so far apart that two vehicles do not touch", () => {
  for (const [index, dock] of docks.entries()) {
    for (const other of docks.slice(index + 1)) {
      expect(distance(dock.position, other.position)).toBeGreaterThan(2 * radius);
    }
  }
});
