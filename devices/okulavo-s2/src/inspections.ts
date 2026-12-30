import type { ClockHold, RunClock } from "@estafet/common/clock";
import {
  DeviceOrders,
  type Order,
  type Refused,
  type StartResult as OrderStartResult,
  type StopLimits,
  type Work,
} from "@estafet/common/orders";

/** What the scheduler asks for. */
export interface NewInspection {
  readonly order: number;
  readonly part: string;
  readonly program: number;
}

interface Finding {
  readonly result: "accepted" | "rejected";
}

/** The state of an order. */
export type Inspection = Order<NewInspection, Finding>;

type Reason = "no_part" | "unknown_program" | "unavailable";

export type StartResult = OrderStartResult<NewInspection, Finding, Reason>;

/** The place for a part in the machine. */
export interface PartPlace {
  /** Returns the name of the part that stands in the machine. */
  readPart(): Promise<PartInPlace | Unavailable>;
  /**
   * Says that the machine starts to work on its part. Returns how the work goes. The same order again
   * gets the same answer.
   */
  startStep(order: number): Promise<PlannedStep | Unavailable>;
  /** Returns how much longer the work takes now. */
  readDelay(): Promise<Delay | Unavailable>;
}

export interface Delay {
  readonly kind: "delay";
  /** It is 0 when the work can end. */
  readonly seconds: number;
}

export type PartInPlace =
  { readonly kind: "part"; readonly name: string } | { readonly kind: "empty" };

/** What the machine finds, and how much longer than the time of its program it needs. */
export interface PlannedStep {
  readonly kind: "step";
  readonly extraSeconds: number;
  readonly result: "accepted" | "rejected";
}

/** Nobody can look into the machine now. */
export interface Unavailable {
  readonly kind: "unavailable";
  readonly message: string;
}

/** Does one inspection at a time, and remembers all orders of the run. */
export class Inspections {
  readonly #clock: RunClock;
  readonly #place: PartPlace;
  readonly #durations: ReadonlyMap<number, number>;
  readonly #orders: DeviceOrders<NewInspection, Finding, Reason>;

  /** `durations` has the time of each program in seconds. `onChange` gets each new state. */
  constructor(
    clock: RunClock,
    place: PartPlace,
    durations: ReadonlyMap<number, number>,
    onChange: (inspection: Inspection) => void,
  ) {
    this.#clock = clock;
    this.#place = place;
    this.#durations = durations;
    this.#orders = new DeviceOrders(
      clock,
      { device: "machine", program: "inspection program" },
      onChange,
    );
  }

  /** Starts an order. A known number does not start the work again. */
  async start(request: NewInspection): Promise<StartResult> {
    return this.#orders.start(request, () => this.#prepare(request));
  }

  get(order: number): Inspection | undefined {
    return this.#orders.get(order);
  }

  /**
   * Accepts no more orders, and waits for the end of the active one and for the question about its last
   * state.
   */
  async stop(limits: StopLimits): Promise<void> {
    await this.#orders.stop(limits);
  }

  async #prepare({
    order,
    part,
    program,
  }: NewInspection): Promise<Work<Finding> | Refused<Reason>> {
    const duration = this.#durations.get(program);
    if (duration === undefined) {
      const message = `The program ${program.toString()} is unknown.`;
      return { kind: "refused", reason: "unknown_program", message };
    }
    const found = await this.#place.readPart();
    if (found.kind === "unavailable") {
      return { kind: "refused", reason: "unavailable", message: found.message };
    }
    if (found.kind === "empty" || found.name !== part) {
      const message = `The part ${part} is not in the machine.`;
      return { kind: "refused", reason: "no_part", message };
    }
    const step = await this.#place.startStep(order);
    if (step.kind === "unavailable") {
      return { kind: "refused", reason: "unavailable", message: step.message };
    }
    return {
      kind: "work",
      run: async (hold, acceptedAt) => {
        await hold.waitUntil(acceptedAt + duration + step.extraSeconds);
        const problem = await this.#waitForDelays(hold);
        if (problem !== undefined) {
          return { state: "failed", failure: problem.message };
        }
        return { state: "done", result: step.result };
      },
    };
  }

  /** Waits until nothing makes the work longer. */
  async #waitForDelays(hold: ClockHold): Promise<Unavailable | undefined> {
    for (;;) {
      const delay = await this.#place.readDelay();
      if (delay.kind === "unavailable") {
        return delay;
      }
      if (delay.seconds === 0) {
        return undefined;
      }
      await hold.waitUntil(this.#clock.now + delay.seconds);
    }
  }
}
