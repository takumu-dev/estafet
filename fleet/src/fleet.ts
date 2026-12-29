import type { RunClock } from "@estafet/common/clock";

import { durationOf, type PlannedTrip, selectTrip, type Trip, type UsedWay } from "./dispatch.js";
import { lengthOf } from "./geometry.js";
import type { Dock, Roads, Way } from "./roads.js";
import {
  type Assignment,
  isEnded,
  type NewTransport,
  type Progress,
  type Transport,
  Transports,
} from "./transports.js";
import type { VehicleLink, VehicleListener, VehicleOrder, VehicleReport } from "./vehicles.js";

/** Gets each transport after each of its changes. */
export type TransportListener = (transport: Transport) => void;

export type Refusal = {
  readonly kind: "refused";
  readonly message: string;
} & {
  readonly reason: "unknown_area" | "same_area" | "wrong_state" | "unknown_order" | "unavailable";
};

/** The result of a request for work. A repeated request finds the work of the first one. */
export type WorkResult =
  { readonly kind: "started" | "known"; readonly transport: Transport } | Refusal;

export type FindResult = { readonly kind: "found"; readonly transport: Transport } | Refusal;

export interface FleetSettings {
  readonly roads: Roads;
  readonly docks: readonly Dock[];
  readonly planned: PlannedTrip;
  /** The name of each vehicle, and the dock where it is at the start. */
  readonly vehicles: ReadonlyMap<string, Dock>;
}

/** The smallest change of an expected arrival that the scheduler gets, in seconds. */
const ARRIVAL_CHANGE = 1;

const stopping: Refusal = {
  kind: "refused",
  reason: "unavailable",
  message: "The fleet manager stops.",
};

const startedAgain =
  "The fleet manager started again during the run, and it does not know its old transports.";

/** What the fleet manager knows about one vehicle. */
interface Vehicle {
  readonly name: string;
  /** Where the vehicle is, or where it goes. No other vehicle can use this dock. */
  dock: Dock;
  /** The last news from the vehicle. Before the first one, it cannot work. */
  report?: VehicleReport;
  /** Why the vehicle cannot work any more. */
  problem?: string;
  /** The number of the transport that the vehicle does. */
  transport?: number;
  order?: ActiveOrder;
}

interface ActiveOrder extends VehicleOrder {
  /** The last point of the path where the vehicle was. */
  passed: number;
  /** The vehicle accepted the order. */
  isKnown: boolean;
  /** The vehicle got the message that it can go on. */
  isReleased: boolean;
}

/** Does the transports with the vehicles. */
export class Fleet implements VehicleListener {
  readonly #clock: RunClock;
  readonly #link: VehicleLink;
  readonly #settings: FleetSettings;
  readonly #listener: TransportListener;
  readonly #transports = new Transports();
  readonly #vehicles: ReadonlyMap<string, Vehicle>;
  #stops = false;
  #whenEnded: () => void = () => undefined;

  constructor(
    clock: RunClock,
    link: VehicleLink,
    settings: FleetSettings,
    listener: TransportListener,
  ) {
    this.#clock = clock;
    this.#link = link;
    this.#settings = settings;
    this.#listener = listener;
    this.#vehicles = new Map([...settings.vehicles].map(([name, dock]) => [name, { name, dock }]));
  }

  find(order: number): FindResult {
    const transport = this.#transports.get(order);
    return transport === undefined ? unknownOrder(order) : { kind: "found", transport };
  }

  /** Accepts a transport. A known number does not start the work again. */
  start(request: NewTransport): WorkResult {
    const known = this.#transports.get(request.order);
    if (known !== undefined) {
      return { kind: "known", transport: known };
    }
    if (this.#stops) {
      return stopping;
    }
    const { startArea, endArea } = request;
    const unknown = [startArea, endArea].find((area) => this.#docksIn(area).length === 0);
    if (unknown !== undefined) {
      const message = `The area ${unknown} has no dock.`;
      return { kind: "refused", reason: "unknown_area", message };
    }
    if (startArea === endArea) {
      const message = "The start and the end are in the same area.";
      return { kind: "refused", reason: "same_area", message };
    }
    const accepted = this.#transports.add(request, this.#clock.now);
    this.#listener(accepted);
    this.#dispatch();
    return { kind: "started", transport: this.#transports.get(request.order) ?? accepted };
  }

  /** The part is on the vehicle, and the arm is not near it. */
  reportLoaded(order: number): WorkResult {
    return this.#release(order, ["at_start"], "loaded");
  }

  /**
   * The vehicle is empty, and the arm is not near it. At the start, the transport ends without its
   * part, and the vehicle stays in its dock.
   */
  reportUnloaded(order: number): WorkResult {
    return this.#release(order, ["at_start", "at_end"], "unloaded");
  }

  onReport(name: string, report: VehicleReport): void {
    const vehicle = this.#vehicles.get(name);
    if (vehicle === undefined || vehicle.problem !== undefined) {
      return;
    }
    // A vehicle also sends its state when nothing changed.
    if (vehicle.report !== undefined && isSame(vehicle.report, report)) {
      return;
    }
    if (vehicle.report === undefined && report.order !== "") {
      this.#stopVehicles(startedAgain);
      return;
    }
    vehicle.report = report;
    const { order } = vehicle;
    if (report.problem !== undefined) {
      this.onLost(name, report.problem);
      return;
    }
    if (order !== undefined && order.id !== report.order && order.isKnown) {
      this.onLost(name, `The vehicle ${name} lost its order.`);
      return;
    }
    if (order?.id === report.order) {
      order.isKnown = true;
      const transport = this.#transportOf(vehicle);
      if (transport !== undefined) {
        order.passed = Math.max(order.passed, report.lastPoint);
        this.#follow(vehicle, order, transport, report);
      }
    }
    this.#dispatch();
  }

  onLost(name: string, problem: string): void {
    const vehicle = this.#vehicles.get(name);
    if (vehicle === undefined || vehicle.problem !== undefined) {
      return;
    }
    if (vehicle.report === undefined) {
      this.#stopVehicles(problem);
      return;
    }
    vehicle.problem = problem;
    const transport = this.#transportOf(vehicle);
    if (transport !== undefined) {
      this.#fail(transport, problem);
    }
    this.#dispatch();
  }

  /** Gives no vehicle more work. Nobody knows where the vehicles and their parts are. */
  #stopVehicles(problem: string): void {
    for (const vehicle of this.#vehicles.values()) {
      vehicle.problem ??= problem;
    }
    this.#dispatch();
  }

  /**
   * Accepts no more transports, and waits for the active ones, so that no transport stays open. The
   * transports that are active when `limit` ends are failed.
   */
  async stop(limit: Promise<unknown>): Promise<void> {
    this.#stops = true;
    if (this.#transports.active.length > 0) {
      const ended = new Promise<void>((resolve) => {
        this.#whenEnded = resolve;
      });
      await Promise.race([ended, limit]);
    }
    for (const transport of this.#transports.active) {
      this.#fail(transport, "The fleet manager stopped.");
    }
  }

  /** Lets the vehicle look at its tray, and then go on. */
  #release(
    number: number,
    from: readonly ("at_start" | "at_end")[],
    to: "loaded" | "unloaded",
  ): WorkResult {
    const transport = this.#transports.get(number);
    if (transport === undefined) {
      const { message, ...refusal } = unknownOrder(number);
      const reason = "The fleet manager possibly started again during the run.";
      return { ...refusal, message: `${message} ${reason}` };
    }
    const vehicle = [...this.#vehicles.values()].find((other) => other.transport === number);
    if (!from.some((state) => state === transport.state) || vehicle?.order === undefined) {
      const later = to === "loaded" ? ["loaded", "to_end", "at_end", "unloaded"] : ["unloaded"];
      if ([...later, "completed", "failed"].includes(transport.state)) {
        return { kind: "known", transport };
      }
      const message = `The transport ${number.toString()} is in the state ${transport.state}.`;
      return { kind: "refused", reason: "wrong_state", message };
    }
    const changed = this.#change(transport, { ...assignment(vehicle), state: to });
    vehicle.order.isReleased = true;
    this.#link.release(vehicle.name, vehicle.order);
    return { kind: "started", transport: changed };
  }

  /** Changes a transport after news about its vehicle. */
  #follow(
    vehicle: Vehicle,
    order: ActiveOrder,
    transport: Transport,
    { waits, isIdle, load }: VehicleReport,
  ): void {
    switch (transport.state) {
      case "to_start":
      case "to_end": {
        const isStart = transport.state === "to_start";
        const expected = isStart ? undefined : transport.part;
        if (!waits) {
          this.#correctArrival(vehicle, order, transport, transport.expectedArrival);
        } else if (load !== expected) {
          this.#failVehicle(vehicle, trayProblem(vehicle.name, expected, load));
        } else {
          const state = isStart ? "at_start" : "at_end";
          this.#change(transport, { ...assignment(vehicle), state });
        }
        return;
      }
      case "loaded":
      case "unloaded": {
        const isStart = transport.state === "loaded";
        const expected = isStart ? transport.part : undefined;
        if (!isIdle || !order.isReleased) {
          return;
        }
        if (load !== expected) {
          this.#failVehicle(vehicle, trayProblem(vehicle.name, expected, load));
          return;
        }
        delete vehicle.order;
        if (!isStart) {
          delete vehicle.transport;
          this.#change(transport, { ...assignment(vehicle), state: "completed" });
        }
        return;
      }
      case "accepted":
      case "at_start":
      case "at_end":
      case "completed":
      case "failed":
        return;
    }
  }

  /** Calculates the arrival again from the part of the path that remains. */
  #correctArrival(
    vehicle: Vehicle,
    order: ActiveOrder,
    transport: Transport,
    expected: number,
  ): void {
    if (order.passed === 0) {
      return;
    }
    const arrival = this.#clock.now + this.#remainingTime(order);
    if (Math.abs(arrival - expected) > ARRIVAL_CHANGE) {
      const state = transport.state === "to_start" ? "to_start" : "to_end";
      const progress = { ...assignment(vehicle), state, expectedArrival: arrival } as const;
      this.#change(transport, progress);
    }
  }

  #remainingTime(order: ActiveOrder): number {
    const remaining = lengthOf(remainingWay(order).points);
    const share = order.way.length === 0 ? 0 : remaining / order.way.length;
    return share * durationOf(this.#settings.planned, order.way);
  }

  /** Starts all trips that are possible now, and ends the transports that would wait forever. */
  #dispatch(): void {
    for (;;) {
      this.#startTrips();
      const [oldest] = this.#transports.active;
      const isBusy = [...this.#vehicles.values()].some((vehicle) => this.#isBusy(vehicle));
      if (oldest === undefined || isBusy) {
        return;
      }
      // No vehicle will move now. Without the oldest transport, the next one can possibly start.
      this.#fail(oldest, this.#blockadeOf(oldest));
    }
  }

  /** Tells if the vehicle will send news without a new trip. */
  #isBusy(vehicle: Vehicle): boolean {
    if (vehicle.problem !== undefined) {
      return false;
    }
    const state = this.#transportOf(vehicle)?.state;
    const waitsForWay = vehicle.order === undefined && (state === undefined || state === "loaded");
    return vehicle.report === undefined || !waitsForWay;
  }

  /** Says why no vehicle can do the next trip of a transport. */
  #blockadeOf({ state, startArea, endArea }: Transport): string {
    const vehicles = [...this.#vehicles.values()];
    if (vehicles.every(({ problem }) => problem !== undefined)) {
      const problems = new Set(vehicles.flatMap(({ problem }) => problem ?? []));
      return ["No vehicle can work.", ...problems].join(" ");
    }
    const area = state === "loaded" ? endArea : startArea;
    const reasons = vehicles.flatMap((vehicle) => {
      const { name, problem, report, transport } = vehicle;
      if (problem !== undefined) {
        return [`The vehicle ${name} cannot drive any more.`];
      }
      const isLeft = transport !== undefined && this.#transportOf(vehicle) === undefined;
      return isLeft ? [`The vehicle ${name} still has the part ${String(report?.load)}.`] : [];
    });
    return [`No vehicle can come to the area ${area}.`, ...reasons].join(" ");
  }

  /** Starts all trips that are possible now. */
  #startTrips(): void {
    const vehicles = [...this.#vehicles.values()];
    // The first state of a vehicle can show that no vehicle is where the run starts.
    if (vehicles.some(({ report, problem }) => report === undefined && problem === undefined)) {
      return;
    }
    for (const vehicle of vehicles) {
      const transport = this.#transportOf(vehicle);
      // The vehicle has its part, and it waits for a free path.
      if (transport?.state === "loaded" && vehicle.order === undefined) {
        const trip = this.#selectTrip([vehicle], this.#docksIn(transport.endArea));
        if (trip !== undefined) {
          this.#drive(vehicle, trip, transport, "end");
        }
      }
    }
    // The oldest transport gets the first free vehicle, so no transport waits forever.
    for (const transport of this.#transports.active) {
      if (transport.state === "accepted") {
        const free = vehicles.filter(isFree);
        const trip = this.#selectTrip(free, this.#docksIn(transport.startArea));
        const vehicle = trip && this.#vehicles.get(trip.vehicle);
        if (trip === undefined || vehicle === undefined) {
          return;
        }
        vehicle.transport = transport.order;
        this.#drive(vehicle, trip, transport, "start");
      }
    }
  }

  #selectTrip(vehicles: readonly Vehicle[], docks: readonly Dock[]): Trip | undefined {
    const others = [...this.#vehicles.values()];
    const { roads, planned } = this.#settings;
    const now = this.#clock.now;
    const used = others.flatMap(({ order, problem }): UsedWay[] => {
      if (order === undefined || isAtEnd(order)) {
        return [];
      }
      // Nobody knows when a vehicle that stands on the road goes on.
      const freeAt = problem === undefined ? now + this.#remainingTime(order) : Infinity;
      return [{ way: remainingWay(order), freeAt }];
    });
    const choices = vehicles.flatMap((vehicle) => {
      const from = vehicle.dock;
      const free = docks.filter((dock) =>
        others.every((other) => other === vehicle || !usesDock(other, dock)),
      );
      // A vehicle that is in the correct area stays in its dock.
      const possible = free.includes(from) ? [from] : free;
      return possible.map((to) => ({ vehicle: vehicle.name, from, to }));
    });
    return selectTrip(roads, planned, now, choices, used);
  }

  #drive(vehicle: Vehicle, trip: Trip, transport: Transport, leg: "start" | "end"): void {
    const order: ActiveOrder = {
      id: `${transport.order.toString()}-${leg}`,
      way: trip.way,
      start: trip.from,
      end: trip.to,
      passed: 0,
      isKnown: false,
      isReleased: false,
    };
    vehicle.order = order;
    vehicle.dock = trip.to;
    this.#link.drive(vehicle.name, order);
    this.#change(transport, {
      ...assignment(vehicle),
      state: leg === "start" ? "to_start" : "to_end",
      expectedArrival: trip.arrival,
    });
  }

  #failVehicle(vehicle: Vehicle, problem: string): void {
    this.onLost(vehicle.name, problem);
  }

  #fail(transport: Transport, failure: string): void {
    const vehicle = [...this.#vehicles.values()].find(
      (other) => other.transport === transport.order,
    );
    const isOnItsWay = vehicle?.order !== undefined && !isAtEnd(vehicle.order);
    this.#change(transport, {
      ...(vehicle && assignment(vehicle)),
      ...(isOnItsWay && "expectedArrival" in transport
        ? { expectedArrival: transport.expectedArrival }
        : {}),
      state: "failed",
      failure,
    });
  }

  #change(transport: Transport, progress: Progress): Transport {
    const changed = this.#transports.change(transport, progress, this.#clock.now);
    this.#listener(changed);
    if (isEnded(changed) && this.#transports.active.length === 0) {
      this.#whenEnded();
    }
    return changed;
  }

  #transportOf({ transport }: Vehicle): Transport | undefined {
    const known = transport === undefined ? undefined : this.#transports.get(transport);
    return known === undefined || isEnded(known) ? undefined : known;
  }

  #docksIn(area: string): readonly Dock[] {
    return this.#settings.docks.filter((dock) => dock.area === area);
  }
}

function unknownOrder(order: number): Refusal {
  const message = `The order ${order.toString()} is unknown.`;
  return { kind: "refused", reason: "unknown_order", message };
}

function assignment({ name, dock }: Vehicle): Assignment {
  return { vehicle: name, dock: dock.name };
}

function isFree({ problem, transport }: Vehicle): boolean {
  return problem === undefined && transport === undefined;
}

function isSame(one: VehicleReport, other: VehicleReport): boolean {
  return (
    one.order === other.order &&
    one.lastPoint === other.lastPoint &&
    one.waits === other.waits &&
    one.isIdle === other.isIdle &&
    one.load === other.load &&
    one.problem === other.problem
  );
}

/** A vehicle also uses the dock that it leaves, until it is at the point in front of the dock. */
function usesDock({ dock, order }: Vehicle, other: Dock): boolean {
  return dock === other || (order?.start === other && order.passed === 0);
}

function isAtEnd({ way, passed }: ActiveOrder): boolean {
  return passed >= way.points.length - 1;
}

function remainingWay({ way, passed }: ActiveOrder): Way {
  const points = way.points.slice(passed);
  return { points, length: lengthOf(points) };
}

function trayProblem(
  vehicle: string,
  expected: string | undefined,
  load: string | undefined,
): string {
  if (expected === undefined) {
    return `The part ${String(load)} is on the vehicle ${vehicle}, which must be empty.`;
  }
  return `The part ${expected} is not on the vehicle ${vehicle}.`;
}
