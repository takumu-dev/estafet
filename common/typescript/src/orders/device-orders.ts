import { setTimeout as delay } from "node:timers/promises";

import type { ClockHold, RunClock } from "../clock/run-clock.js";

/** What the scheduler asks for. Each device adds its own data. */
export interface NewOrder {
  readonly order: number;
}

/** The state of an order. Each state has only the fields that are correct for it. */
export type Order<Request extends NewOrder, Result = unknown> = Request & {
  readonly acceptedAt: number;
} & (
    | { readonly state: "accepted" | "running" }
    | ({ readonly state: "done"; readonly endedAt: number } & Result)
    | { readonly state: "failed"; readonly failure: string; readonly endedAt: number }
  );

/** How the messages of a device name the device and its program. */
export interface DeviceNames {
  /** For example "machine". */
  readonly device: string;
  /** For example "inspection program". */
  readonly program: string;
}

/**
 * How long a program that stops can wait. Each function starts one of the times. They are times of
 * the computer, because the clock of the run can also stop.
 */
export interface StopLimits {
  /** For the end of the active order. */
  readonly order: () => Promise<unknown>;
  /** For the question about the last state, from the end of the order. */
  readonly lastState: () => Promise<unknown>;
}

/**
 * The limits of all programs. The scheduler asks one time in each second of the run, and the 3D world
 * can be slower than real time.
 */
export const stopLimits: StopLimits = {
  order: () => delay(30_000, undefined, { ref: false }),
  lastState: () => delay(3_000, undefined, { ref: false }),
};

type State = "accepted" | "running" | "done" | "failed";

/** How the work of an order ended. */
export type OrderEnd<Result = unknown> =
  ({ readonly state: "done" } & Result) | { readonly state: "failed"; readonly failure: string };

/** Why the device does not start an order. The number of the order stays free. */
export interface Refused<Reason extends string> {
  readonly kind: "refused";
  readonly reason: Reason;
  readonly message: string;
}

/** The work of an order that the device can start now. */
export interface Work<Result = unknown> {
  readonly kind: "work";
  /** Does the work. The hold keeps the clock of a fast run until the work ends. */
  run(hold: ClockHold, acceptedAt: number): Promise<OrderEnd<Result>>;
}

export type StartResult<Request extends NewOrder, Result, Reason extends string> =
  | { readonly kind: "started" | "known"; readonly order: Order<Request, Result> }
  | Refused<Reason | "busy" | "unavailable">;

/** Each state, and the states that can come after it. */
const nextStates: Readonly<Record<State, readonly State[]>> = {
  accepted: ["running", "failed"],
  running: ["done", "failed"],
  done: [],
  failed: [],
};

/** The rules that are the same for each device: one order at a time, and no order two times. */
export class DeviceOrders<Request extends NewOrder, Result, Reason extends string> {
  readonly #clock: RunClock;
  readonly #names: DeviceNames;
  readonly #onChange: (order: Order<Request, Result>) => void;
  readonly #orders = new Map<number, Order<Request, Result>>();
  #active: Request["order"] | undefined;
  /** The work of the last order. */
  #work: Promise<void> = Promise.resolve();
  #stops = false;
  /** The last order that ended, until somebody gets its last state. */
  #unread: Request["order"] | undefined;
  #onRead: () => void = () => undefined;
  /** The start before this one. The device looks at one request at a time. */
  #lastStart: Promise<unknown> = Promise.resolve();

  /** `onChange` gets each new state. */
  constructor(
    clock: RunClock,
    names: DeviceNames,
    onChange: (order: Order<Request, Result>) => void = () => undefined,
  ) {
    this.#clock = clock;
    this.#names = names;
    this.#onChange = onChange;
  }

  /**
   * Starts an order. A known number does not start the work again. `prepare` looks if the device can
   * do the work. It runs only when the device is free.
   */
  async start(
    request: Request,
    prepare: () => Promise<Work<Result> | Refused<Reason | "unavailable">>,
  ): Promise<StartResult<Request, Result, Reason>> {
    const start = this.#lastStart
      // An error of an earlier start belongs to its caller.
      .catch(() => undefined)
      .then(() => this.#start(request, prepare));
    this.#lastStart = start;
    return start;
  }

  /**
   * Returns the state of an order for the one who asked for it. After this, `stop` does not wait any
   * more for somebody who gets the last state, so the program itself must not use this method.
   */
  get(order: number): Order<Request, Result> | undefined {
    const found = this.#orders.get(order);
    if (found !== undefined && order === this.#unread) {
      this.#unread = undefined;
      this.#onRead();
    }
    return found;
  }

  /**
   * Accepts no more orders, and waits for the active one, so that no order stays open. When its limit
   * ends first, the active order is failed. Then waits until somebody gets the last state, because
   * nobody can ask for it after the end of the program.
   */
  async stop(limits: StopLimits): Promise<void> {
    this.#stops = true;
    await Promise.race([this.#work, limits.order()]);
    const active = this.#active === undefined ? undefined : this.#orders.get(this.#active);
    if (active !== undefined) {
      this.#end(active, active.acceptedAt, {
        state: "failed",
        failure: `The ${this.#names.program} stopped.`,
      });
    }
    if (this.#unread !== undefined) {
      const read = new Promise<void>((resolve) => {
        this.#onRead = resolve;
      });
      await Promise.race([read, limits.lastState()]);
    }
  }

  async #start(
    request: Request,
    prepare: () => Promise<Work<Result> | Refused<Reason | "unavailable">>,
  ): Promise<StartResult<Request, Result, Reason>> {
    const known = this.get(request.order);
    if (known !== undefined) {
      return { kind: "known", order: known };
    }
    if (this.#isStopping()) {
      return this.#stopping();
    }
    if (this.#active !== undefined) {
      const message = `The ${this.#names.device} is busy with the order ${this.#active.toString()}.`;
      return { kind: "refused", reason: "busy", message };
    }
    const work = await prepare();
    if (work.kind === "refused") {
      return work;
    }
    // The program can stop while the device looks for the part.
    if (this.#isStopping()) {
      return this.#stopping();
    }
    const acceptedAt = this.#clock.now;
    const order: Order<Request, Result> = { ...request, acceptedAt, state: "accepted" };
    this.#orders.set(request.order, order);
    this.#active = request.order;
    this.#work = this.#do(request, acceptedAt, work);
    return { kind: "started", order };
  }

  async #do(request: Request, acceptedAt: number, work: Work<Result>): Promise<void> {
    const hold = this.#clock.hold();
    this.#change({ ...request, acceptedAt, state: "running" });
    const end = await work.run(hold, acceptedAt);
    // A stop can end the order before its work ends.
    if (this.#active === request.order) {
      this.#end(request, acceptedAt, end);
    }
    hold.release();
  }

  #end(request: Request, acceptedAt: number, end: OrderEnd<Result>): void {
    this.#change({ ...request, acceptedAt, ...end, endedAt: this.#clock.now });
    this.#active = undefined;
    this.#unread = request.order;
  }

  #isStopping(): boolean {
    return this.#stops;
  }

  #stopping(): Refused<"unavailable"> {
    const message = `The ${this.#names.program} stops.`;
    return { kind: "refused", reason: "unavailable", message };
  }

  #change(next: Order<Request, Result>): void {
    const state = this.#orders.get(next.order)?.state;
    if (state === undefined || !nextStates[state].includes(next.state)) {
      throw new Error(`An order cannot go from ${String(state)} to ${next.state}.`);
    }
    this.#orders.set(next.order, next);
    this.#onChange(next);
  }
}
