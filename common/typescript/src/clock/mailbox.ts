import { setTimeout as delay } from "node:timers/promises";

/** The longest time that a message needs, in milliseconds of real time. Then the message is lost. */
const LOST_MS = 5000;

/**
 * Counts the messages between programs that do not answer each other.
 *
 * The clock of the calculated world must not move while a message is on its way. The world gets the
 * number of messages from the sender, and gives it to the receiver.
 */
export class Mailbox {
  readonly #lostMs: number;
  readonly #sent = new Map<string, number>();
  readonly #received = new Map<string, number>();
  #wake: () => void = () => undefined;

  constructor(lostMs = LOST_MS) {
    this.#lostMs = lostMs;
  }

  /** The number of messages to each program, from the start on. */
  get sent(): ReadonlyMap<string, number> {
    return this.#sent;
  }

  /** Says that a message goes to a program now. */
  countSent(program: string): void {
    this.#sent.set(program, (this.#sent.get(program) ?? 0) + 1);
  }

  /** Says that a message came from a program. Its work must hold the clock before this. */
  countReceived(program: string): void {
    this.#received.set(program, (this.#received.get(program) ?? 0) + 1);
    this.#wake();
  }

  /**
   * Waits until these numbers of messages came from the other programs. Returns the names of the
   * programs that lost messages. Nobody waits for a lost message again.
   */
  async waitUntilReceived(counts: ReadonlyMap<string, number>): Promise<string[]> {
    const missing = (): [string, number][] =>
      [...counts].filter(([program, count]) => (this.#received.get(program) ?? 0) < count);
    const end = new AbortController();
    const limit = delay(this.#lostMs, "over", { signal: end.signal }).catch(() => "over");
    let isOver = false;
    while (!isOver && missing().length > 0) {
      const changed = new Promise<void>((resolve) => {
        this.#wake = resolve;
      });
      isOver = (await Promise.race([changed, limit])) === "over";
    }
    end.abort();
    const lost = missing();
    for (const [program, count] of lost) {
      this.#received.set(program, count);
    }
    return lost.map(([program]) => program);
  }
}
