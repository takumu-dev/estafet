import { type Client, ConnectError, createClient, type Transport } from "@connectrpc/connect";

import type { Axes, AxisPositions } from "./fork.js";
import { CalculatedMoves, StorageHardware, WorldLink } from "./generated/world/world_pb.js";
import type { PlaceContent, Places, Unavailable } from "./storage.js";

/** The longest time for an answer of the world program, in milliseconds of real time. */
const ANSWER_MS = 10_000;
/** The 3D world can be slower than real time, but not slower than this. */
const SLOWEST_WORLD = 1 / 3;

/** The places of the run, behind the world link. */
export class WorldPlaces implements Places {
  readonly #places: Client<typeof WorldLink>;
  readonly #moves: Client<typeof CalculatedMoves>;
  readonly #answerMs: number;

  constructor(transport: Transport, answerMs = ANSWER_MS) {
    this.#places = createClient(WorldLink, transport);
    this.#moves = createClient(CalculatedMoves, transport);
    this.#answerMs = answerMs;
  }

  async readPart(place: string): Promise<PlaceContent | Unavailable> {
    try {
      const { part } = await this.#places.getPlace({ place }, { timeoutMs: this.#answerMs });
      return part === "" ? { kind: "empty" } : { kind: "part", name: part };
    } catch (error) {
      return unavailable(error);
    }
  }

  /** Puts a part into a place immediately. Only the calculated world can do this. */
  async putPart(part: string, place: string): Promise<Unavailable | undefined> {
    try {
      await this.#moves.putPart({ part, place }, { timeoutMs: this.#answerMs });
      return undefined;
    } catch (error) {
      return unavailable(error);
    }
  }
}

/** The axes of one storage robot, behind the world link. */
export class WorldAxes implements Axes {
  readonly #client: Client<typeof StorageHardware>;
  readonly #robot: string;
  readonly #answerMs: number;

  constructor(transport: Transport, robot: string, answerMs = ANSWER_MS) {
    this.#client = createClient(StorageHardware, transport);
    this.#robot = robot;
    this.#answerMs = answerMs;
  }

  async read(): Promise<AxisPositions | Unavailable> {
    try {
      const { positions } = await this.#client.getAxes(
        { robot: this.#robot },
        { timeoutMs: this.#answerMs },
      );
      return positions ?? noPositions;
    } catch (error) {
      return unavailable(error);
    }
  }

  async move(target: AxisPositions, seconds: number): Promise<AxisPositions | Unavailable> {
    try {
      const { positions } = await this.#client.moveAxes(
        { robot: this.#robot, target, duration: seconds },
        { timeoutMs: Math.ceil((seconds * 1000) / SLOWEST_WORLD) + this.#answerMs },
      );
      return positions ?? noPositions;
    } catch (error) {
      return unavailable(error);
    }
  }
}

const noPositions: Unavailable = {
  kind: "unavailable",
  message: "The world program did not send the positions of the robot.",
};

function unavailable(error: unknown): Unavailable {
  const { message } = ConnectError.from(error);
  return { kind: "unavailable", message: `The world program did not do a request: ${message}` };
}
