/** What the scheduler asks for. */
export interface NewTransport {
  readonly order: number;
  readonly part: string;
  readonly startArea: string;
  readonly endArea: string;
}

/** The vehicle of a transport, and the dock where it is or where it goes now. */
export interface Assignment {
  readonly vehicle: string;
  readonly dock: string;
}

/** The state of a transport. Each state has only the fields that are correct for it. */
export type Progress =
  | { readonly state: "accepted" }
  | ({ readonly state: "to_start" | "to_end"; readonly expectedArrival: number } & Assignment)
  | ({ readonly state: "at_start" | "loaded" | "at_end" | "unloaded" | "completed" } & Assignment)
  | ({
      readonly state: "failed";
      readonly failure: string;
      /** Only for a vehicle that did not come to its dock. */
      readonly expectedArrival?: number;
    } & Partial<Assignment>);

export type Transport = NewTransport & {
  readonly acceptedAt: number;
  /** When the transport got its present data. */
  readonly changedAt: number;
} & Progress;

export type TransportState = Transport["state"];

/** Each state, and the states that can come after it. */
const nextStates: Readonly<Record<TransportState, readonly TransportState[]>> = {
  accepted: ["to_start", "failed"],
  // The expected arrival can change, so this state can come after itself.
  to_start: ["to_start", "at_start", "failed"],
  // Without a part, the transport ends at its start.
  at_start: ["loaded", "unloaded", "failed"],
  loaded: ["to_end", "failed"],
  to_end: ["to_end", "at_end", "failed"],
  at_end: ["unloaded", "failed"],
  unloaded: ["completed", "failed"],
  completed: [],
  failed: [],
};

export function isEnded({ state }: Transport): boolean {
  return nextStates[state].length === 0;
}

/** All transports of the run. */
export class Transports {
  readonly #transports = new Map<number, Transport>();

  add(request: NewTransport, acceptedAt: number): Transport {
    const transport: Transport = {
      ...request,
      acceptedAt,
      changedAt: acceptedAt,
      state: "accepted",
    };
    this.#transports.set(request.order, transport);
    return transport;
  }

  get(order: number): Transport | undefined {
    return this.#transports.get(order);
  }

  /** The transports that are not completed or failed, with the oldest one first. */
  get active(): readonly Transport[] {
    return [...this.#transports.values()].filter((transport) => !isEnded(transport));
  }

  change(transport: Transport, progress: Progress, changedAt: number): Transport {
    const { order, part, startArea, endArea, acceptedAt } = transport;
    const state = this.#transports.get(order)?.state;
    if (state === undefined || !nextStates[state].includes(progress.state)) {
      throw new Error(`A transport cannot go from ${String(state)} to ${progress.state}.`);
    }
    const next = { order, part, startArea, endArea, acceptedAt, changedAt, ...progress };
    this.#transports.set(order, next);
    return next;
  }
}
