import type { Factory, Position } from "./factory.js";
import { floorObjects } from "./objects.js";

/** The part of the floor that the plan shows, in metres. The y axis goes up. */
export interface ViewBox {
  readonly left: number;
  readonly bottom: number;
  readonly width: number;
  readonly height: number;
}

/** The space around the positions of the objects, so that the largest object is in view. */
const margin = 1;

export function viewBoxOf(factory: Factory): ViewBox {
  const positions = floorObjects(factory).map((object) => object.entry.position);
  const [left, right] = range(positions.map(([x]) => x));
  const [bottom, top] = range(positions.map(([, y]) => y));
  return { left, bottom, width: right - left, height: top - bottom };
}

function range(values: readonly number[]): readonly [number, number] {
  return [Math.floor(Math.min(...values) - margin), Math.ceil(Math.max(...values) + margin)];
}

/** How many metres one pixel of the plan is. The plan is as large as possible in its frame. */
export function metersPerPixel(
  view: ViewBox,
  frame: { readonly width: number; readonly height: number },
): number {
  return Math.max(view.width / frame.width, view.height / frame.height);
}

/** The whole metres in the view, for the lines of the grid. */
export function wholeMeters(start: number, length: number): number[] {
  return Array.from({ length: length + 1 }, (_, index) => start + index);
}

/** A point in SVG, where the y axis goes down. */
export function toSvg([x, y]: Position): Position {
  return [x, -y];
}
