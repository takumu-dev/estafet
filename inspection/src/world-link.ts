import { PassThrough } from "node:stream";
import { setTimeout as delay } from "node:timers/promises";

import type { MessageInitShape } from "@bufbuild/protobuf";
import { type Client, ConnectError, createClient, type Transport } from "@connectrpc/connect";

import { Clock, type FollowRequestSchema } from "./generated/clock/clock_pb.js";
import { WorldLink } from "./generated/world/world_pb.js";
import type { PartInPlace, PartPlace, PlannedStep, Unavailable } from "./inspections.js";
import type { RunClock } from "./run-clock.js";

type RequestContent = NonNullable<MessageInitShape<typeof FollowRequestSchema>["content"]>;

/** The time between two tries to connect, in milliseconds of real time. */
const RETRY_MS = 1000;

/** The longest time for an answer of the world program, in milliseconds of real time. */
const ANSWER_MS = 10_000;

/**
 * Moves the clock with the time of the run. Connects again when the connection stops.
 *
 * The clock of the calculated world stands still until this program confirms the time. The program
 * does this when no work holds its own clock.
 */
export async function followClock(
  transport: Transport,
  program: string,
  clock: RunClock,
  signal: AbortSignal,
  warn: (message: string) => void,
): Promise<void> {
  const client = createClient(Clock, transport);
  // After a lost connection, the world asks for the same time again.
  let worked = false;
  for (;;) {
    const requests = new PassThrough({ objectMode: true });
    const send = (content: RequestContent): void => {
      requests.write({ content });
    };
    send({ case: "join", value: { program } });
    let isConfirmed = false;
    try {
      for await (const { time, mustConfirm } of client.follow(requests, { signal })) {
        if (isConfirmed) {
          // The world continues, so it has the confirmation.
          worked = false;
        }
        clock.advanceTo(time);
        if (mustConfirm) {
          await clock.waitUntilIdle();
          worked = clock.takeWorked() || worked;
          send({ case: "confirmation", value: { worked } });
          isConfirmed = true;
        }
      }
    } catch (error) {
      if (signal.aborted) {
        return;
      }
      warn(`No connection to the clock: ${ConnectError.from(error).message}`);
    } finally {
      requests.end();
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
}

function unavailable(error: unknown): Unavailable {
  const message = `The world program did not answer: ${ConnectError.from(error).message}`;
  return { kind: "unavailable", message };
}
