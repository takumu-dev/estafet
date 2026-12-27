import { type Client, ConnectError, createClient, type Transport } from "@connectrpc/connect";

import { WorldLink } from "./generated/world/world_pb.js";
import type { PartInPlace, PartPlace, PlannedStep, Unavailable } from "./inspections.js";

/** The longest time for an answer of the world program, in milliseconds of real time. */
const ANSWER_MS = 10_000;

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
