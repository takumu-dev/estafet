import type { RunClock } from "@estafet/common/clock";

/** What the scheduler asks for. */
export interface NewInspection {
  readonly order: number;
  readonly part: string;
  readonly program: number;
}

/** The state of an order. Each state has only the fields that are correct for it. */
export type Inspection = NewInspection & { readonly acceptedAt: number } & (
    | { readonly state: "accepted" | "running" }
    | { readonly state: "done"; readonly result: "accepted" | "rejected"; readonly endedAt: number }
    | { readonly state: "failed"; readonly failure: string; readonly endedAt: number }
  );

/** Each state, and the states that can come after it. */
const nextStates: Readonly<Record<Inspection["state"], readonly Inspection["state"][]>> = {
  accepted: ["running", "failed"],
  running: ["done", "failed"],
  done: [],
  failed: [],
};

export type StartResult =
  | { readonly kind: "started" | "known"; readonly inspection: Inspection }
  | {
      readonly kind: "refused";
      readonly reason: "busy" | "no_part" | "unknown_program" | "unavailable";
      readonly message: string;
    };

const stopping: StartResult = {
  kind: "refused",
  reason: "unavailable",
  message: "The inspection program stops.",
};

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
  readonly #clock: RunClock;
  readonly #place: PartPlace;
  readonly #durations: ReadonlyMap<number, number>;
  readonly #onChange: (inspection: Inspection) => void;
  readonly #orders = new Map<number, Inspection>();
  #active: number | undefined;
  /** The work of the last order. It ends when the time of the inspection ends. */
  #work: Promise<void> = Promise.resolve();
  #stops = false;
  /** The start before this one. The machine looks at one request at a time. */
  #lastStart: Promise<unknown> = Promise.resolve();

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
    this.#onChange = onChange;
  }

  /** Starts an order. A known number does not start the work again. */
  async start(request: NewInspection): Promise<StartResult> {
    const start = this.#lastStart.then(() => this.#start(request));
    this.#lastStart = start;
    return start;
  }

  get(order: number): Inspection | undefined {
    return this.#orders.get(order);
  }

  /**
   * Accepts no more orders, and waits for the active one, so that no order stays open. When `limit`
   * ends first, the active order is failed.
   */
  async stop(limit: Promise<unknown>): Promise<void> {
    this.#stops = true;
    await Promise.race([this.#work, limit]);
    const active = this.#active === undefined ? undefined : this.#orders.get(this.#active);
    if (active !== undefined) {
      this.#end(active, { state: "failed", failure: "The inspection program stopped." });
    }
  }

  async #start(request: NewInspection): Promise<StartResult> {
    const known = this.#orders.get(request.order);
    if (known !== undefined) {
      return { kind: "known", inspection: known };
    }
    const duration = this.#durations.get(request.program);
    if (duration === undefined) {
      const message = `The program ${request.program.toString()} is unknown.`;
      return { kind: "refused", reason: "unknown_program", message };
    }
    if (this.#isStopping()) {
      return stopping;
    }
    if (this.#active !== undefined) {
      const message = `The machine is busy with the order ${this.#active.toString()}.`;
      return { kind: "refused", reason: "busy", message };
    }
    const found = await this.#place.readPart();
    if (found.kind === "unavailable") {
      return { kind: "refused", reason: "unavailable", message: found.message };
    }
    if (found.kind === "empty" || found.name !== request.part) {
      const message = `The part ${request.part} is not in the machine.`;
      return { kind: "refused", reason: "no_part", message };
    }
    const step = await this.#place.startStep(request.order);
    if (step.kind === "unavailable") {
      return { kind: "refused", reason: "unavailable", message: step.message };
    }
    // The program can stop while the machine looks for the part.
    if (this.#isStopping()) {
      return stopping;
    }
    const inspection: Inspection = {
      ...request,
      acceptedAt: this.#clock.now,
      state: "accepted",
    };
    this.#orders.set(request.order, inspection);
    this.#active = request.order;
    this.#work = this.#inspect(inspection, duration + step.extraSeconds, step.result);
    return { kind: "started", inspection };
  }

  async #inspect(
    inspection: Inspection,
    duration: number,
    result: PlannedStep["result"],
  ): Promise<void> {
    const hold = this.#clock.hold();
    this.#change({ ...inspection, state: "running" });
    await hold.waitUntil(inspection.acceptedAt + duration);
    // A stop can end the order before its time.
    if (this.#active === inspection.order) {
      this.#end(inspection, { state: "done", result });
    }
    hold.release();
  }

  #end(
    { order, part, program, acceptedAt }: Inspection,
    end: { state: "done"; result: "accepted" | "rejected" } | { state: "failed"; failure: string },
  ): void {
    const endedAt = this.#clock.now;
    this.#change({ order, part, program, acceptedAt, ...end, endedAt });
    this.#active = undefined;
  }

  #isStopping(): boolean {
    return this.#stops;
  }

  #change(next: Inspection): void {
    const state = this.#orders.get(next.order)?.state;
    if (state === undefined || !nextStates[state].includes(next.state)) {
      throw new Error(`An order cannot go from ${String(state)} to ${next.state}.`);
    }
    this.#orders.set(next.order, next);
    this.#onChange(next);
  }
}
