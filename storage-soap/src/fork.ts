import type { OrderEnd } from "@estafet/common/orders";

import type { PlacePosition } from "./run-file.js";
import type { MovePart, Places, Unavailable } from "./storage.js";

/** The position of the fork in metres. See `AxisPositions` in api/world/world.proto. */
export interface AxisPositions {
  readonly along: number;
  readonly height: number;
  readonly reach: number;
}

const axisNames = ["along", "height", "reach"] as const;

/** The three axes of the robot. */
export interface Axes {
  /** Returns the real positions. */
  read(): Promise<AxisPositions | Unavailable>;
  /** Moves all axes smoothly, and returns the real positions at the end. */
  move(target: AxisPositions, seconds: number): Promise<AxisPositions | Unavailable>;
}

/** How far the fork is below the surface of a place when it moves in or out without a part. */
const below = 0.012;
/** How far the fork is above the surface when it carries a part. The part is then free. */
const above = 0.015;
/** The largest permitted distance from the target at the end of a movement, for each axis. */
const tolerance = 0.005;

/**
 * The limits of the axes, in metres and seconds. A part lies on the fork without fingers, so the
 * acceleration must be much smaller than the friction permits.
 */
const maxSpeed: AxisPositions = { along: 0.6, height: 0.4, reach: 0.4 };
const maxAcceleration = 1;
/** The relation of the peaks to the mean values in a movement that starts and ends smoothly. */
const speedPeak = 1.875;
const accelerationPeak = 5.774;
const shortestSeconds = 0.3;

/** Why the order cannot go on. `undefined` is no problem. */
type Problem = string | undefined;

/** Moves parts with the fork of the robot. */
export function forkMover(
  axes: Axes,
  places: Places,
  positions: ReadonlyMap<string, PlacePosition>,
): MovePart {
  return async (part, origin, target): Promise<OrderEnd> => {
    const from = positions.get(origin);
    const to = positions.get(target);
    if (from === undefined || to === undefined) {
      throw new Error(`There is no position for ${origin} or ${target}.`);
    }
    const fork = new Fork(axes);
    const steps: (() => Promise<Problem>)[] = [
      // After a failed order, the fork can still be in a place.
      () => fork.move({ reach: 0 }),
      () => fork.move({ along: from.along, height: from.surface - below }),
      () => fork.move({ reach: from.reach }),
      () => fork.move({ height: from.surface + above }),
      () => fork.move({ reach: 0 }),
      () => checkPlace(places, origin, (name) => name !== part, `The part ${part} did not move.`),
      () => fork.move({ along: to.along, height: to.surface + above }),
      () => fork.move({ reach: to.reach }),
      () => fork.move({ height: to.surface - below }),
      () => fork.move({ reach: 0 }),
      () =>
        checkPlace(
          places,
          target,
          (name) => name === part,
          `The part ${part} is not in the place ${target}.`,
        ),
    ];
    for (const step of steps) {
      const failure = await step();
      if (failure !== undefined) {
        return { state: "failed", failure };
      }
    }
    return { state: "done" };
  };
}

/** Returns a problem when the content of a place is not correct. */
async function checkPlace(
  places: Places,
  place: string,
  isCorrect: (part: string | undefined) => boolean,
  problem: string,
): Promise<Problem> {
  const content = await places.readPart(place);
  if (content.kind === "unavailable") {
    return content.message;
  }
  return isCorrect(content.kind === "part" ? content.name : undefined) ? undefined : problem;
}

/** Moves the axes, and remembers where they must be. */
class Fork {
  readonly #axes: Axes;
  #target: AxisPositions | undefined;

  constructor(axes: Axes) {
    this.#axes = axes;
  }

  /** Moves some axes, and holds the other ones. */
  async move(change: Partial<AxisPositions>): Promise<Problem> {
    const start = this.#target ?? (await this.#axes.read());
    if ("kind" in start) {
      return start.message;
    }
    const target = { ...start, ...change };
    const end = await this.#axes.move(target, secondsFor(start, target));
    if ("kind" in end) {
      return end.message;
    }
    this.#target = target;
    const axis = axisNames.find((name) => Math.abs(end[name] - target[name]) > tolerance);
    if (axis === undefined) {
      return undefined;
    }
    const distance = Math.round(Math.abs(end[axis] - target[axis]) * 1000).toString();
    return `The fork stopped ${distance} mm from its target (${axis}).`;
  }
}

/** The time of a movement in which no axis is faster than its limits. */
function secondsFor(start: AxisPositions, target: AxisPositions): number {
  const times = axisNames.flatMap((axis) => {
    const distance = Math.abs(target[axis] - start[axis]);
    return [
      (speedPeak * distance) / maxSpeed[axis],
      Math.sqrt((accelerationPeak * distance) / maxAcceleration),
    ];
  });
  return Math.max(shortestSeconds, ...times);
}
