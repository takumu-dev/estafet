import type { Dock, Roads, Way } from "./roads.js";

/** The planned time of a trip: a fixed part, and a part for each metre. In seconds. */
export interface PlannedTrip {
  readonly fixed: number;
  readonly perMeter: number;
}

export function durationOf(trip: PlannedTrip, way: Way): number {
  // A vehicle that is in the correct dock needs no time.
  return way.length === 0 ? 0 : trip.fixed + trip.perMeter * way.length;
}

/** A vehicle that can drive, and a free dock where it can go. */
export interface Choice {
  readonly vehicle: string;
  readonly from: Dock;
  readonly to: Dock;
}

/** A path on which a vehicle drives now, from its last point on. */
export interface UsedWay {
  readonly way: Way;
  /** When the vehicle will be at the end of the path. */
  readonly freeAt: number;
}

/** A trip that can start now. */
export interface Trip extends Choice {
  readonly way: Way;
  readonly arrival: number;
}

/**
 * Selects the vehicle, the dock and the path with the earliest arrival.
 *
 * A vehicle gets a path only when no other vehicle needs a part of it. Otherwise it waits in its
 * dock, or it takes a different path. Nobody ever waits on the road, so the vehicles cannot stop
 * each other. Returns undefined when it is better to wait, or when no trip is possible now.
 */
export function selectTrip(
  roads: Roads,
  planned: PlannedTrip,
  now: number,
  choices: readonly Choice[],
  used: readonly UsedWay[],
): Trip | undefined {
  let best: Trip | undefined;
  let earliest = Infinity;
  const compare = (arrival: number, trip: Trip | undefined): void => {
    if (arrival < earliest) {
      [best, earliest] = [trip, arrival];
    }
  };
  const compareStart = (choice: Choice, way: Way): void => {
    const arrival = now + durationOf(planned, way);
    compare(arrival, { ...choice, way, arrival });
  };
  for (const choice of choices) {
    const direct = roads.find(choice.from, choice.to);
    if (direct === undefined) {
      continue;
    }
    const inTheWay = used.filter(({ way }) => roads.areNear(direct, way));
    if (inTheWay.length === 0) {
      compareStart(choice, direct);
      continue;
    }
    const start = Math.max(now, ...inTheWay.map(({ freeAt }) => freeAt));
    compare(start + durationOf(planned, direct), undefined);
    const avoid = used.map(({ way }) => way);
    const around = roads.find(choice.from, choice.to, avoid);
    if (around !== undefined) {
      compareStart(choice, around);
    }
  }
  return best;
}
