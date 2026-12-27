import {
  distance,
  distanceBetweenLines,
  distanceToPolygon,
  lengthOf,
  type Point,
  pointsAround,
  type Polygon,
} from "./geometry.js";

/** A place where a vehicle stops beside an arm. */
export interface Dock {
  readonly name: string;
  readonly area: string;
  /** The center of the vehicle in the dock. */
  readonly position: Point;
  /** The direction of the vehicle in the dock, in radians. */
  readonly turn: number;
  /** The point in front of the dock. A vehicle can turn there, and it then drives straight in. */
  readonly approach: Point;
}

/** The path of a vehicle between two docks. */
export interface Way {
  /** The vehicle turns only at these points. The first and the last one are docks. */
  readonly points: readonly Point[];
  /** The length in metres. */
  readonly length: number;
}

/** The size of a vehicle, in metres. */
export interface VehicleSize {
  readonly length: number;
  readonly width: number;
  /** The free space around a vehicle that drives. */
  readonly clearance: number;
}

/** How much longer a path can be to save one turn, in metres. A vehicle stops when it turns. */
const TURN_COST = 1;

/** The approach points have exactly the smallest distance. Rounded numbers must not change this. */
const ROUNDING = 1e-6;

/**
 * Finds the paths of the vehicles around all objects.
 *
 * The shortest path around objects turns only near their corners. Thus the points around the corners
 * and the straight lines between them are sufficient, and a grid is not necessary.
 */
export class Roads {
  readonly #objects: readonly Polygon[];
  readonly #points: readonly Point[];
  /** The points that are always the same: those around the objects, and the approach points. */
  #fixed: ReadonlySet<Point> = new Set();
  /** The known straight lines between fixed points, and if they are away from all objects. */
  readonly #lines = new Map<Point, Map<Point, boolean>>();
  readonly #directWays = new Map<string, Way | undefined>();
  /** The distance from the center of a vehicle to an object. The vehicle can turn everywhere. */
  readonly #objectDistance: number;
  /** The distance between the centers of two vehicles. */
  readonly #vehicleDistance: number;

  /** A vehicle can stand in each dock, so all docks are objects for those that drive. */
  constructor(obstacles: readonly Polygon[], docks: readonly Dock[], size: VehicleSize) {
    const radius = Math.hypot(size.length, size.width) / 2;
    this.#objectDistance = radius + size.clearance - ROUNDING;
    this.#vehicleDistance = 2 * radius + size.clearance - ROUNDING;
    this.#objects = [...obstacles, ...docks.map((dock) => vehicleArea(dock, size))];
    this.#points = this.#objects
      .flat()
      .flatMap((corner) => pointsAround(corner, this.#objectDistance))
      .filter((point) => this.#isAwayFromObjects(point, point));
    this.#fixed = new Set([...this.#points, ...docks.map(({ approach }) => approach)]);
  }

  /**
   * Returns the best path between two docks that stays away from the paths in `avoid`, or undefined
   * when there is none.
   */
  find(from: Dock, to: Dock, avoid: readonly Way[] = []): Way | undefined {
    if (avoid.length > 0) {
      return this.#calculate(from, to, avoid);
    }
    // The objects do not move, so the path without other vehicles is always the same.
    const name = `${from.name} ${to.name}`;
    if (!this.#directWays.has(name)) {
      this.#directWays.set(name, this.#calculate(from, to, avoid));
    }
    return this.#directWays.get(name);
  }

  #calculate(from: Dock, to: Dock, avoid: readonly Way[]): Way | undefined {
    if (from === to) {
      return { points: [from.position], length: 0 };
    }
    const middle = this.#search(from.approach, to.approach, avoid);
    if (middle === undefined) {
      return undefined;
    }
    const points = [from.position, ...middle, to.position];
    const way = { points, length: lengthOf(points) };
    return avoid.some((other) => this.areNear(way, other)) ? undefined : way;
  }

  /** Tells if two vehicles can touch each other when they drive on these paths at the same time. */
  areNear(one: Way, other: Way): boolean {
    return distanceBetweenLines(one.points, other.points) < this.#vehicleDistance;
  }

  /** Dijkstra's algorithm. It adds the straight distance to the end, and thus looks at less points. */
  #search(start: Point, end: Point, avoid: readonly Way[]): Point[] | undefined {
    const around = avoid
      .flatMap((way) => way.points)
      .flatMap((point) => pointsAround(point, this.#vehicleDistance));
    const open = new Set([end, ...this.#points, ...around]);
    const costs = new Map<Point, number>([[start, 0]]);
    const before = new Map<Point, Point>();
    open.add(start);
    for (;;) {
      let next: Point | undefined;
      let best = Infinity;
      for (const point of open) {
        const total = (costs.get(point) ?? Infinity) + distance(point, end);
        if (total < best) {
          [next, best] = [point, total];
        }
      }
      if (next === undefined) {
        return undefined;
      }
      if (next === end) {
        return pathTo(end, before);
      }
      open.delete(next);
      const cost = (costs.get(next) ?? 0) + TURN_COST;
      for (const point of open) {
        const total = cost + distance(next, point);
        if (total < (costs.get(point) ?? Infinity) && this.#isFree(next, point, avoid)) {
          costs.set(point, total);
          before.set(point, next);
        }
      }
    }
  }

  #isFree(a: Point, b: Point, avoid: readonly Way[]): boolean {
    return (
      avoid.every((way) => distanceBetweenLines([a, b], way.points) >= this.#vehicleDistance) &&
      this.#isAwayFromObjects(a, b)
    );
  }

  #isAwayFromObjects(a: Point, b: Point): boolean {
    const known = this.#lines.get(a)?.get(b);
    if (known !== undefined) {
      return known;
    }
    const isAway = this.#objects.every(
      (object) => distanceToPolygon(a, b, object) >= this.#objectDistance,
    );
    if (this.#fixed.has(a) && this.#fixed.has(b)) {
      const lines = this.#lines.get(a) ?? new Map<Point, boolean>();
      this.#lines.set(a, lines.set(b, isAway));
    }
    return isAway;
  }
}

function pathTo(end: Point, before: ReadonlyMap<Point, Point>): Point[] {
  const path = [end];
  for (let point = before.get(end); point !== undefined; point = before.get(point)) {
    path.unshift(point);
  }
  return path;
}

/** The area of a vehicle that stands in a dock. */
function vehicleArea({ position, turn }: Dock, { length, width }: VehicleSize): Polygon {
  const [cos, sin] = [Math.cos(turn), Math.sin(turn)];
  const corners: readonly [number, number][] = [
    [-1, -1],
    [1, -1],
    [1, 1],
    [-1, 1],
  ];
  return corners.map(([along, across]) => {
    const [forward, left] = [(along * length) / 2, (across * width) / 2];
    return {
      x: position.x + forward * cos - left * sin,
      y: position.y + forward * sin + left * cos,
    };
  });
}
