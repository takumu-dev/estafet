import { PassThrough } from "node:stream";
import { setTimeout as delay } from "node:timers/promises";

import { type Client, ConnectError, createClient, type Transport } from "@connectrpc/connect";

import { MachineState, WorldLink } from "./generated/world/world_pb.js";
import type {
  Delay,
  Inspection,
  PartInPlace,
  PartPlace,
  PlannedStep,
  Unavailable,
} from "./inspections.js";

/** The longest time for an answer of the world program, in milliseconds of real time. */
const ANSWER_MS = 10_000;
/** The time between two tries to connect, in milliseconds of real time. */
const RETRY_MS = 1000;
/**
 * How often the machine shows the same state again, in milliseconds of real time. The world program
 * thus knows that this program still works.
 */
const REPEAT_MS = 2000;

/** What the machine shows for each state of its last order. */
const machineStates: Readonly<Record<Inspection["state"], MachineState>> = {
  accepted: MachineState.WORKS,
  running: MachineState.WORKS,
  done: MachineState.WAITS,
  failed: MachineState.ERROR,
};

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

  async readPart(): Promise<PartInPlace | Unavailable> {
    try {
      const { part } = await this.#client.getPlace(
        { place: this.#place },
        { timeoutMs: this.#answerMs },
      );
      return part === "" ? { kind: "empty" } : { kind: "part", name: part };
    } catch (error) {
      return unavailable(error);
    }
  }

  async startStep(order: number): Promise<PlannedStep | Unavailable> {
    try {
      const { extraSeconds, rejected } = await this.#client.startProcess(
        { machine: this.#place, order },
        { timeoutMs: this.#answerMs },
      );
      return { kind: "step", extraSeconds, result: rejected ? "rejected" : "accepted" };
    } catch (error) {
      return unavailable(error);
    }
  }

  async readDelay(): Promise<Delay | Unavailable> {
    try {
      const { seconds } = await this.#client.getDelay(
        { device: this.#place },
        { timeoutMs: this.#answerMs },
      );
      return { kind: "delay", seconds };
    } catch (error) {
      return unavailable(error);
    }
  }
}

/** Shows what the machine does in its signal light and in its moving parts. */
export class WorldStateDisplay {
  readonly #client: Client<typeof WorldLink>;
  readonly #machine: string;
  readonly #repeatMs: number;
  /** The machine waits until its first order. */
  #state = MachineState.WAITS;
  /** The requests of the open connection. */
  #requests = new PassThrough({ objectMode: true });

  constructor(transport: Transport, machine: string, repeatMs = REPEAT_MS) {
    this.#client = createClient(WorldLink, transport);
    this.#machine = machine;
    this.#repeatMs = repeatMs;
  }

  /** Shows the new state of an order. The order does not wait for the display. */
  show({ state }: Inspection): void {
    this.#state = machineStates[state];
    this.#send();
  }

  /**
   * Keeps the connection open until `signal` stops it. After a lost connection, it shows the last
   * state again. `warn` gets a sentence about each problem of the connection.
   */
  async run(signal: AbortSignal, warn: (message: string) => void): Promise<void> {
    const stopped = (): boolean => signal.aborted;
    while (!stopped()) {
      this.#requests = new PassThrough({ objectMode: true });
      this.#send();
      const repeating = setInterval(() => {
        this.#send();
      }, this.#repeatMs);
      try {
        await this.#client.showMachineState(this.#requests, { signal });
      } catch (error) {
        if (!stopped()) {
          warn(`The machine cannot show its state: ${ConnectError.from(error).message}`);
        }
      } finally {
        clearInterval(repeating);
      }
      // Only a stop of the program ends the pause early.
      await delay(RETRY_MS, undefined, { signal }).catch(() => undefined);
    }
  }

  #send(): void {
    this.#requests.write({ machine: this.#machine, state: this.#state });
  }
}

function unavailable(error: unknown): Unavailable {
  const message = `The world program did not answer: ${ConnectError.from(error).message}`;
  return { kind: "unavailable", message };
}
