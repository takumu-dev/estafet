import type { Position } from "./factory.js";

/** The objects move in steps of 5 cm with the mouse. */
const step = 0.05;

/** Removes the small errors of the calculation, such as 0.30000000000000004. */
export function round(value: number): number {
  // The sum with 0 changes -0 to 0.
  return Math.round(value * 1000) / 1000 + 0;
}

export function snap([x, y]: Position): Position {
  return [round(Math.round(x / step) * step), round(Math.round(y / step) * step)];
}

export function plus([x, y]: Position, [dx, dy]: Position): Position {
  return [round(x + dx), round(y + dy)];
}

export function minus([x, y]: Position, [dx, dy]: Position): Position {
  return [round(x - dx), round(y - dy)];
}

export function distance([x, y]: Position, [otherX, otherY]: Position): number {
  return Math.hypot(x - otherX, y - otherY);
}

/** The point at a distance from another one, in a direction in degrees. */
export function pointAt([x, y]: Position, degrees: number, length: number): Position {
  const angle = (degrees * Math.PI) / 180;
  return [round(x + length * Math.cos(angle)), round(y + length * Math.sin(angle))];
}

/** An angle from 0 to 360 degrees, without 360. */
export function normalTurn(degrees: number): number {
  return round(((degrees % 360) + 360) % 360);
}

/** The position that is the farthest from all others. The first one wins when two are equal. */
export function freest(positions: readonly Position[], others: readonly Position[]): Position {
  const [first, ...more] = positions;
  if (!first) {
    throw new Error("There must be a minimum of one position.");
  }
  const space = (position: Position): number =>
    Math.min(...others.map((other) => distance(position, other)));
  return more.reduce((best, next) => (space(next) > space(best) + step ? next : best), first);
}
