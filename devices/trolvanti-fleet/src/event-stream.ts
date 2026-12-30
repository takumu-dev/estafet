import type { ServerResponse } from "node:http";

import type { OrderReports } from "@estafet/common/clock";

import { realTimer, type StopTimer, type Timer } from "./timer.js";

/** The time between two signs of life, in milliseconds of real time. */
export const ALIVE_MS = 5000;

/** Sends server-sent events to all clients, and counts them for each order. */
export class EventStream {
  readonly #clients = new Set<ServerResponse>();
  readonly #counts = new Map<number, number>();
  readonly #changed = new Set<number>();
  readonly #stopSignsOfLife: StopTimer;

  /** The clients can thus find out that this program does not work any more. */
  constructor(timer: Timer = realTimer) {
    this.#stopSignsOfLife = timer.every(ALIVE_MS, () => {
      this.#write("alive", {});
    });
  }

  /** Gives all events to a client from now on. */
  add(client: ServerResponse): void {
    client.writeHead(200, { "content-type": "text/event-stream", "cache-control": "no-store" });
    // The client gets the answer now, and not together with the first event.
    client.write(": connected\n\n");
    this.#clients.add(client);
    client.on("close", () => {
      this.#clients.delete(client);
    });
  }

  send(order: number, name: string, data: object): void {
    if (this.#clients.size === 0) {
      return;
    }
    this.#counts.set(order, (this.#counts.get(order) ?? 0) + 1);
    this.#changed.add(order);
    this.#write(name, data);
  }

  /** Returns the number of events of each order that has new ones since the last call. */
  takeNewReports(): OrderReports[] {
    const orders = [...this.#changed];
    this.#changed.clear();
    return orders.map((order) => ({ order, count: this.#counts.get(order) ?? 0 }));
  }

  close(): void {
    this.#stopSignsOfLife();
    for (const client of this.#clients) {
      client.end();
    }
  }

  #write(name: string, data: object): void {
    for (const client of this.#clients) {
      client.write(`event: ${name}\ndata: ${JSON.stringify(data)}\n\n`);
    }
  }
}
