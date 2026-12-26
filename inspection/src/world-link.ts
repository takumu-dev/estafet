import { setTimeout as delay } from "node:timers/promises";

import { type Client, ConnectError, createClient, type Transport } from "@connectrpc/connect";

import { Clock } from "./generated/clock/clock_pb.js";
import { WorldLink } from "./generated/world/world_pb.js";
import type { PartInPlace, PartPlace } from "./inspections.js";
import type { RunClock } from "./run-clock.js";

/** The time between two tries to connect, in milliseconds of real time. */
const RETRY_MS = 1000;

/** The longest time for an answer of the world program, in milliseconds of real time. */
const ANSWER_MS = 10_000;

/** Moves the clock with the time of the run. Connects again when the connection stops. */
export async function followClock(
  transport: Transport,
  clock: RunClock,
  signal: AbortSignal,
  warn: (message: string) => void,
): Promise<void> {
  const client = createClient(Clock, transport);
  for (;;) {
    try {
      for await (const { time } of client.watch({}, { signal })) {
        clock.advanceTo(time);
      }
    } catch (error) {
      if (signal.aborted) {
        return;
      }
      warn(`No connection to the clock: ${ConnectError.from(error).message}`);
    }
    try {
      await delay(RETRY_MS, undefined, { signal });
    } catch {
      // Only a stop of the program ends the pause early.
      return;
    }
  }
}

/** The place for a part in the machine, behind the world link. */
export class WorldPartPlace implements PartPlace {
  readonly #client: Client<typeof WorldLink>;
  readonly #place: string;
  readonly #answerMs: number;

  constructor(transport: Transport, place: string, answerMs = ANSWER_MS) {
    this.#answerMs = answerMs;
    this.#client = createClient(WorldLink, transport);
    this.#place = place;
  }

  async readPart(): Promise<PartInPlace> {
    try {
      const { part } = await this.#client.getPlace(
        { place: this.#place },
        { timeoutMs: this.#answerMs },
      );
      return part === "" ? { kind: "empty" } : { kind: "part", name: part };
    } catch (error) {
      const message = `The world program did not answer: ${ConnectError.from(error).message}`;
      return { kind: "unavailable", message };
    }
  }
}
