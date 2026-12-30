// Vehicles that drive on their paths with a constant speed. Only tests use this module.
import type { RunClock } from "@estafet/common/clock";

import { distance, type Point } from "./geometry.js";
import type { Dock } from "./roads.js";
import type { VehicleLink, VehicleListener, VehicleOrder, VehicleReport } from "./vehicles.js";

interface MovingVehicle {
  position: Point;
  order?: VehicleOrder;
  passed: number;
  isReleased: boolean;
  load?: string;
}

export class MovingVehicles implements VehicleLink {
  readonly orders: [string, VehicleOrder][] = [];
  readonly vehicles: ReadonlyMap<string, MovingVehicle>;
  listener: VehicleListener | undefined;
  readonly #clock: RunClock;
  readonly #speed: number;

  /** `speed` is in metres per second. */
  constructor(clock: RunClock, starts: ReadonlyMap<string, Dock>, speed: number) {
    this.#clock = clock;
    this.#speed = speed;
    this.vehicles = new Map(
      [...starts].map(([name, { position }]) => [name, { position, passed: 0, isReleased: false }]),
    );
  }

  drive(name: string, order: VehicleOrder): void {
    this.orders.push([name, order]);
    const vehicle = this.vehicle(name);
    vehicle.order = order;
    vehicle.passed = 0;
    vehicle.isReleased = false;
  }

  release(name: string): void {
    this.vehicle(name).isReleased = true;
  }

  vehicle(name: string): MovingVehicle {
    const vehicle = this.vehicles.get(name);
    if (vehicle === undefined) {
      throw new Error(`The test has no vehicle ${name}.`);
    }
    return vehicle;
  }

  report(name: string, change: Partial<VehicleReport> = {}): void {
    const { order, passed, isReleased, load } = this.vehicle(name);
    const isAtEnd = order === undefined || passed >= order.way.points.length - 1;
    this.listener?.onReport(name, {
      order: order?.id ?? "",
      lastPoint: passed,
      waits: order !== undefined && isAtEnd && !isReleased,
      isIdle: order === undefined || (isAtEnd && isReleased),
      load,
      problem: undefined,
      ...change,
    });
  }

  /** Moves the time and all vehicles, and lets them send their states. */
  advance(seconds: number): void {
    this.#clock.advanceTo(this.#clock.now + seconds);
    for (const [name, vehicle] of this.vehicles) {
      let way = seconds * this.#speed;
      for (;;) {
        const next = vehicle.order?.way.points[vehicle.passed + 1];
        if (next === undefined) {
          break;
        }
        const rest = distance(vehicle.position, next);
        if (rest > way) {
          const share = way / rest;
          vehicle.position = {
            x: vehicle.position.x + share * (next.x - vehicle.position.x),
            y: vehicle.position.y + share * (next.y - vehicle.position.y),
          };
          break;
        }
        way -= rest;
        vehicle.position = next;
        vehicle.passed += 1;
        this.report(name);
      }
      this.report(name);
    }
  }
}
