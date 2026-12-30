import type { Dock, Way } from "./roads.js";

/** A trip of a vehicle. At its end, the vehicle waits until it gets a trigger. */
export interface VehicleOrder {
  /** Unique for all orders of a vehicle. */
  readonly id: string;
  readonly way: Way;
  /** Where the trip starts. */
  readonly start: Dock;
  readonly end: Dock;
}

/** What a vehicle says about itself. */
export interface VehicleReport {
  /** The last order that the vehicle accepted. It is empty before the first one. */
  readonly order: string;
  /** The last point of the order where the vehicle was. The first one is 0. */
  readonly lastPoint: number;
  /** The vehicle is at the end of its order, and it waits for the trigger. */
  readonly waits: boolean;
  /** The order ended. The vehicle can take the next one. */
  readonly isIdle: boolean;
  /** The part on the tray. */
  readonly load: string | undefined;
  /** Why the vehicle cannot do its order. */
  readonly problem: string | undefined;
}

/** Sends messages to the vehicles. It sends a message again until the vehicle has it. */
export interface VehicleLink {
  drive(vehicle: string, order: VehicleOrder): void;
  /** Ends the wait of the vehicle at the end of its order. */
  release(vehicle: string, order: VehicleOrder): void;
}

/** Gets the news about the vehicles. */
export interface VehicleListener {
  onReport(vehicle: string, report: VehicleReport): void;
  /** The vehicle cannot work any more. */
  onLost(vehicle: string, problem: string): void;
}
