/** A point on the floor of the factory, in metres. */
export interface Point {
  readonly x: number;
  readonly y: number;
}

/** The corners of a convex area, counterclockwise. */
export type Polygon = readonly Point[];

export function distance(a: Point, b: Point): number {
  return Math.hypot(b.x - a.x, b.y - a.y);
}

/** The length of a line through all points. */
export function lengthOf(points: readonly Point[]): number {
  return pairs(points).reduce((sum, [a, b]) => sum + distance(a, b), 0);
}

/** The shortest distance between two lines that go through all their points. */
export function distanceBetweenLines(one: readonly Point[], other: readonly Point[]): number {
  return Math.min(
    ...segments(one).flatMap(([a, b]) =>
      segments(other).map(([c, d]) => distanceBetweenSegments(a, b, c, d)),
    ),
  );
}

/** The shortest distance between a straight line and an area. It is 0 when they touch. */
export function distanceToPolygon(a: Point, b: Point, polygon: Polygon): number {
  if (isInside(a, polygon)) {
    return 0;
  }
  return Math.min(
    ...polygon.map((corner, index) =>
      distanceBetweenSegments(a, b, corner, polygon[(index + 1) % polygon.length] ?? corner),
    ),
  );
}

/** Points around a center. The straight line between two neighbors stays outside of the circle. */
export function pointsAround(center: Point, radius: number): Point[] {
  const count = 8;
  // The small addition keeps the lines outside also after the numbers are rounded.
  const reach = (radius / Math.cos(Math.PI / count)) * 1.001;
  return Array.from({ length: count }, (_, index) => {
    const angle = (2 * Math.PI * index) / count;
    return { x: center.x + reach * Math.cos(angle), y: center.y + reach * Math.sin(angle) };
  });
}

function pairs(points: readonly Point[]): [Point, Point][] {
  return points.slice(1).flatMap((point, index) => {
    const before = points[index];
    return before === undefined ? [] : [[before, point]];
  });
}

/** The parts of a line. A line with one point has one part without a length. */
function segments(points: readonly Point[]): [Point, Point][] {
  const [first] = points;
  return points.length === 1 && first !== undefined ? [[first, first]] : pairs(points);
}

function distanceBetweenSegments(a: Point, b: Point, c: Point, d: Point): number {
  if (doCross(a, b, c, d)) {
    return 0;
  }
  return Math.min(
    distanceToSegment(a, c, d),
    distanceToSegment(b, c, d),
    distanceToSegment(c, a, b),
    distanceToSegment(d, a, b),
  );
}

function distanceToSegment(point: Point, a: Point, b: Point): number {
  const [dx, dy] = [b.x - a.x, b.y - a.y];
  const square = dx * dx + dy * dy;
  const share = square === 0 ? 0 : ((point.x - a.x) * dx + (point.y - a.y) * dy) / square;
  const along = Math.min(1, Math.max(0, share));
  return distance(point, { x: a.x + along * dx, y: a.y + along * dy });
}

/** Tells on which side of the line from a to b a point is: more than 0 is the left side. */
function side(a: Point, b: Point, point: Point): number {
  return (b.x - a.x) * (point.y - a.y) - (b.y - a.y) * (point.x - a.x);
}

function doCross(a: Point, b: Point, c: Point, d: Point): boolean {
  return side(a, b, c) * side(a, b, d) < 0 && side(c, d, a) * side(c, d, b) < 0;
}

function isInside(point: Point, polygon: Polygon): boolean {
  return polygon.every(
    (corner, index) => side(corner, polygon[(index + 1) % polygon.length] ?? corner, point) >= 0,
  );
}
