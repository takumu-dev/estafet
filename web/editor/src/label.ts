import type { Point, Shape } from "./editor-source.js";

/** Where the name of an object is: along its longest side, so that it covers no other object. */
export interface LabelPosition {
  /** Relative to the position of the object, without its turn. */
  readonly center: Point;
  /** The angle on the screen, counterclockwise in degrees. A person can always read the text. */
  readonly angle: number;
}

/** A side must be longer than the other one by this factor to give the direction of the name. */
const longSide = 1.3;
/** The name of a row is beside its places, in metres. */
const besidePlaces = 0.075;

export function labelOf(shape: Shape | undefined, turn: number, isRow: boolean): LabelPosition {
  const [largest = { center: { x: 0, y: 0 }, width: 0, depth: 0 }] = (shape?.outlines ?? [])
    .map(boundsOf)
    .sort((one, other) => other.width * other.depth - one.width * one.depth);
  const { center, width, depth } = largest;
  return {
    center: isRow ? { x: center.x, y: center.y - besidePlaces } : center,
    angle: isRow || width > depth * longSide ? readable(turn) : deepAngle(width, depth, turn),
  };
}

function deepAngle(width: number, depth: number, turn: number): number {
  return depth > width * longSide ? readable(turn + 90) : 0;
}

/** Turns a text by a half turn when it is upside down. The result is from -90 to 90 degrees. */
function readable(angle: number): number {
  const half = ((angle % 180) + 180) % 180;
  return half > 90 ? half - 180 : half;
}

function boundsOf(corners: readonly Point[]): { center: Point; width: number; depth: number } {
  const xs = corners.map(({ x }) => x);
  const ys = corners.map(({ y }) => y);
  const [left, right] = [Math.min(...xs), Math.max(...xs)];
  const [front, back] = [Math.min(...ys), Math.max(...ys)];
  return {
    center: { x: (left + right) / 2, y: (front + back) / 2 },
    width: right - left,
    depth: back - front,
  };
}

/** How far the shape of an object goes to the top of the plan, from the position of the object. */
export function topOf(shape: Shape | undefined, turn: number): number {
  const angle = (turn * Math.PI) / 180;
  const corners = (shape?.outlines ?? []).flat();
  return Math.max(0, ...corners.map(({ x, y }) => x * Math.sin(angle) + y * Math.cos(angle)));
}
