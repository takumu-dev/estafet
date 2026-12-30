import { RunClock } from "@estafet/common/clock";
import type { OrderEnd } from "@estafet/common/orders";
import { beforeEach, expect, test } from "vitest";

import { type Axes, type AxisPositions, forkMover } from "./fork.js";
import type { PlaceContent, Unavailable } from "./storage.js";

const away: Unavailable = { kind: "unavailable", message: "The world is away." };
const positions = new Map([
  ["storage-in", { along: -0.16, surface: 0.45, reach: -0.22 }],
  ["storage-2-3", { along: 0.16, surface: 0.52, reach: 0.22 }],
]);

interface Movement {
  readonly start: AxisPositions;
  readonly target: AxisPositions;
  readonly seconds: number;
}

/** A robot and its places. The fork takes a part along when it lifts the part. */
class FakeRobot implements Axes {
  position: AxisPositions = { along: 0, height: 0.45, reach: 0 };
  readonly parts = new Map([["storage-in", "B1"]]);
  readonly movements: Movement[] = [];
  /** The number of the movement that goes wrong. */
  broken = Infinity;
  /** What happens then. */
  problem: "away" | "stuck" | "slips" = "away";
  carried: string | undefined;

  read(): Promise<AxisPositions | Unavailable> {
    return Promise.resolve(this.position);
  }

  move(target: AxisPositions, seconds: number): Promise<AxisPositions | Unavailable> {
    const isBroken = this.movements.length === this.broken;
    this.movements.push({ start: this.position, target, seconds });
    if (isBroken && this.problem === "away") {
      return Promise.resolve(away);
    }
    if (isBroken && this.problem === "stuck") {
      return Promise.resolve({ ...target, reach: target.reach + 0.02 });
    }
    this.#carry(target, isBroken);
    this.position = target;
    return Promise.resolve(target);
  }

  readPart(place: string): Promise<PlaceContent | Unavailable> {
    const name = this.parts.get(place);
    return Promise.resolve(name === undefined ? { kind: "empty" } : { kind: "part", name });
  }

  #carry(target: AxisPositions, slips: boolean): void {
    for (const [place, { along, surface, reach }] of positions) {
      if (target.reach !== reach || target.along !== along) {
        continue;
      }
      const [start, end] = [this.position.height - surface, target.height - surface];
      const part = this.parts.get(place);
      if (start < 0 && end > 0 && part !== undefined && !slips) {
        this.carried = part;
        this.parts.delete(place);
      }
      if (start > 0 && end < 0 && this.carried !== undefined && !slips) {
        this.parts.set(place, this.carried);
        this.carried = undefined;
      }
    }
  }
}

let robot: FakeRobot;

beforeEach(() => {
  robot = new FakeRobot();
});

async function store(): Promise<OrderEnd> {
  return forkMover(robot, robot, positions)(
    "B1",
    "storage-in",
    "storage-2-3",
    new RunClock().hold(),
  );
}

test("the fork takes a part out of one place and puts it into the other one", async () => {
  expect(await store()).toEqual({ state: "done" });

  expect([...robot.parts]).toEqual([["storage-2-3", "B1"]]);
  expect(robot.position.reach).toBe(0);
});

test("the robot goes along the rack and up only when the fork is in the lane", async () => {
  await store();

  const travels = robot.movements.filter(({ start, target }) => start.along !== target.along);
  expect(travels).toHaveLength(2);
  expect(travels.every(({ start, target }) => start.reach === 0 && target.reach === 0)).toBe(true);
  // The fork is below the surface when it is empty, and above the surface when it carries a part.
  const heights = robot.movements
    .filter(({ start, target }) => start.reach === 0 && target.reach !== 0)
    .map(({ target }) => target.height);
  expect(heights[0]).toBeLessThan(0.45);
  expect(heights[1]).toBeGreaterThan(0.52);
});

test("no movement is so fast that a part can slip on the fork", async () => {
  await store();

  for (const { start, target, seconds } of robot.movements) {
    for (const axis of ["along", "height", "reach"] as const) {
      const distance = Math.abs(target[axis] - start[axis]);
      // The peak of a movement that starts and ends smoothly.
      expect((5.774 * distance) / seconds ** 2).toBeLessThanOrEqual(1.0001);
    }
  }
});

test("no axis is faster than its limit, also in a high and long rack", async () => {
  const farCell = new Map(positions).set("storage-2-3", { along: 6, surface: 3, reach: 0.22 });

  await forkMover(robot, robot, farCell)("B1", "storage-in", "storage-2-3", new RunClock().hold());

  const limits = { along: 0.6, height: 0.4, reach: 0.4 };
  for (const { start, target, seconds } of robot.movements) {
    for (const axis of ["along", "height", "reach"] as const) {
      const distance = Math.abs(target[axis] - start[axis]);
      // The highest speed of a movement that starts and ends smoothly.
      expect((1.875 * distance) / seconds).toBeLessThanOrEqual(limits[axis] * 1.0001);
    }
  }
});

test("a fork that is still in a place goes back first", async () => {
  robot.position = { along: 0.16, height: 0.53, reach: 0.22 };

  await store();

  expect(robot.movements[0]?.target).toEqual({ along: 0.16, height: 0.53, reach: 0 });
});

test.each<["away" | "stuck" | "slips", number, string]>([
  ["away", 2, "The world is away."],
  ["stuck", 2, "The fork stopped 20 mm from its target (reach)."],
  ["slips", 3, "The part B1 did not move."],
  ["slips", 7, "The part B1 is not in the place storage-2-3."],
])("a problem fails the order: %s in the movement %i", async (problem, movement, failure) => {
  robot.problem = problem;
  robot.broken = movement;

  expect(await store()).toEqual({ state: "failed", failure });
});

test("the order fails when the robot does not know its position", async () => {
  robot.read = () => Promise.resolve(away);

  expect(await store()).toEqual({ state: "failed", failure: "The world is away." });
  expect(robot.movements).toEqual([]);
});
