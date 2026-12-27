import { PassThrough } from "node:stream";
import { setTimeout as delay } from "node:timers/promises";

import type { MessageInitShape } from "@bufbuild/protobuf";
import { ConnectError, createClient, type Transport } from "@connectrpc/connect";

import { Clock, type FollowRequestSchema } from "../generated/clock/clock_pb.js";
import { Mailbox } from "./mailbox.js";
import type { RunClock } from "./run-clock.js";

type RequestContent = NonNullable<MessageInitShape<typeof FollowRequestSchema>["content"]>;

/** The time between two tries to connect, in milliseconds of real time. */
const RETRY_MS = 1000;

/** How many reports a device sent for one order. */
export interface OrderReports {
  readonly order: number;
  readonly count: number;
}

export interface ClockSettings {
  /** The connection to the world program. */
  readonly transport: Transport;
  /** The name of this program in the run. */
  readonly program: string;
  /** The clock that gets the time. */
  readonly clock: RunClock;
  /** Stops the connection. */
  readonly signal: AbortSignal;
  /** Gets a sentence about each problem of the connection. */
  readonly warn: (message: string) => void;
  /** Returns the orders with new reports, for a device that sends reports by itself. */
  readonly takeNewReports?: () => readonly OrderReports[];
  /** Counts the messages from and to other programs that do not answer them. */
  readonly mailbox?: Mailbox;
}

/**
 * Moves the clock with the time of the run. Connects again when the connection stops.
 *
 * The clock of the calculated world stands still until this program confirms the time. The program
 * does this when it has all messages of other programs, and when no work holds its own clock.
 */
export async function followClock(settings: ClockSettings): Promise<void> {
  const { transport, program, clock, signal, warn } = settings;
  const { takeNewReports = (): readonly OrderReports[] => [], mailbox = new Mailbox() } = settings;
  const client = createClient(Clock, transport);
  // After a lost connection, the world asks for the same time again.
  let worked = false;
  let reports: readonly OrderReports[] = [];
  for (;;) {
    const requests = new PassThrough({ objectMode: true });
    const send = (content: RequestContent): void => {
      requests.write({ content });
    };
    send({ case: "join", value: { program } });
    let isConfirmed = false;
    try {
      for await (const time of client.follow(requests, { signal })) {
        if (isConfirmed) {
          // The world continues, so it has the confirmation.
          worked = false;
          reports = [];
        }
        clock.advanceTo(time.time);
        if (time.mustConfirm) {
          const expected = new Map(time.messages.map((entry) => [entry.program, entry.count]));
          for (const sender of await mailbox.waitUntilReceived(expected)) {
            warn(`Messages of ${sender} did not come.`);
          }
          await clock.waitUntilIdle();
          worked = clock.takeWorked() || worked;
          reports = [...reports, ...takeNewReports()];
          const messages = [...mailbox.sent].map(([to, count]) => ({ program: to, count }));
          send({ case: "confirmation", value: { worked, reports: [...reports], messages } });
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
