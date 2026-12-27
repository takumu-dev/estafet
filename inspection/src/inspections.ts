import type { RunClock } from "@estafet/common/clock";
import {
  DeviceOrders,
  type Order,
  type Refused,
  type StartResult as OrderStartResult,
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
   * Accepts no more orders, and waits for the active one, so that no order stays open. When `limit`
   * ends first, the active order is failed.
   */
  async stop(limit: Promise<unknown>): Promise<void> {
    await this.#orders.stop(limit);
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
        return { state: "done", result: step.result };
      },
    };
  }
}
