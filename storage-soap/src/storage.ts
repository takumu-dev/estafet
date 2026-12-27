import type { ClockHold, RunClock } from "@estafet/common/clock";
import {
  DeviceOrders,
  type Order,
  type OrderEnd,
  type Refused,
  type StartResult as OrderStartResult,
  type Work,
} from "@estafet/common/orders";

/** Into a cell, or out of it. */
export type Task = "store" | "retrieve";

/** What the scheduler asks for. */
export interface NewStorageOrder {
  readonly order: number;
  readonly task: Task;
  readonly part: string;
  readonly row: number;
  readonly column: number;
}

/** The state of an order. */
export type StorageOrder = Order<NewStorageOrder>;

export type Reason =
  | "unknown_cell"
  | "cell_full"
  | "cell_empty"
  | "transfer_place_full"
  | "transfer_place_empty"
  | "different_part"
  | "unavailable";

export type StartResult = OrderStartResult<NewStorageOrder, unknown, Reason>;

/** Where the parts are. */
export interface Places {
  /** Returns the name of the part in a place. */
  readPart(place: string): Promise<PlaceContent | Unavailable>;
}

export type PlaceContent =
  { readonly kind: "part"; readonly name: string } | { readonly kind: "empty" };

/** Nobody can look into the place now. */
export interface Unavailable {
  readonly kind: "unavailable";
  readonly message: string;
}

/** Moves one part between two places. The hold keeps the clock of a fast run during the work. */
export type MovePart = (
  part: string,
  origin: string,
  target: string,
  hold: ClockHold,
) => Promise<OrderEnd>;

/** The names of the places of a rack. */
export interface Rack {
  readonly incoming: string;
  readonly outgoing: string;
  readonly cells: readonly Cell[];
}

export interface Cell {
  readonly place: string;
  readonly row: number;
  readonly column: number;
}

/** A place of an order, with the words for its messages. */
interface Stop {
  readonly place: string;
  readonly text: string;
  readonly reasons: { readonly empty: Reason; readonly full: Reason };
}

const cellReasons = { empty: "cell_empty", full: "cell_full" } as const;
const transferReasons = { empty: "transfer_place_empty", full: "transfer_place_full" } as const;

/** Does one move at a time, and remembers all orders of the run. */
export class Storage {
  readonly #rack: Rack;
  readonly #places: Places;
  readonly #movePart: MovePart;
  readonly #orders: DeviceOrders<NewStorageOrder, unknown, Reason>;

  constructor(clock: RunClock, rack: Rack, places: Places, movePart: MovePart) {
    this.#rack = rack;
    this.#places = places;
    this.#movePart = movePart;
    this.#orders = new DeviceOrders(clock, {
      device: "storage robot",
      program: "program of the storage robot",
    });
  }

  /** Starts an order. A known number does not start the work again. */
  async start(request: NewStorageOrder): Promise<StartResult> {
    return this.#orders.start(request, () => this.#prepare(request));
  }

  get(order: number): StorageOrder | undefined {
    return this.#orders.get(order);
  }

  /**
   * Accepts no more orders, and waits for the active one, so that no order stays open. When `limit`
   * ends first, the active order is failed.
   */
  async stop(limit: Promise<unknown>): Promise<void> {
    await this.#orders.stop(limit);
  }

  async #prepare(request: NewStorageOrder): Promise<Work | Refused<Reason>> {
    const { task, part, row, column } = request;
    const name = `in row ${row.toString()} and column ${column.toString()}`;
    const found = this.#rack.cells.find((item) => item.row === row && item.column === column);
    if (found === undefined) {
      return { kind: "refused", reason: "unknown_cell", message: `The rack has no cell ${name}.` };
    }
    const cell: Stop = { place: found.place, text: `The cell ${name}`, reasons: cellReasons };
    const transferPlace: Stop =
      task === "store"
        ? {
            place: this.#rack.incoming,
            text: "The transfer place for incoming parts",
            reasons: transferReasons,
          }
        : {
            place: this.#rack.outgoing,
            text: "The transfer place for outgoing parts",
            reasons: transferReasons,
          };
    const [origin, target] = task === "store" ? [transferPlace, cell] : [cell, transferPlace];

    return (
      (await this.#problemAt(origin, part)) ??
      (await this.#problemAt(target, undefined)) ?? {
        kind: "work",
        run: (hold) => this.#movePart(part, origin.place, target.place, hold),
      }
    );
  }

  /** Returns why a place does not have the part that it must have. `undefined` is no part. */
  async #problemAt(
    { place, text, reasons }: Stop,
    part: string | undefined,
  ): Promise<Refused<Reason> | undefined> {
    const content = await this.#places.readPart(place);
    if (content.kind === "unavailable") {
      return { kind: "refused", reason: "unavailable", message: content.message };
    }
    if (content.kind === "empty") {
      return part === undefined
        ? undefined
        : { kind: "refused", reason: reasons.empty, message: `${text} is empty.` };
    }
    if (content.name === part) {
      return undefined;
    }
    const reason = part === undefined ? reasons.full : "different_part";
    return { kind: "refused", reason, message: `${text} has the part ${content.name}.` };
  }
}
