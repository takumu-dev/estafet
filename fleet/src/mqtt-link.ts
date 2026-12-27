import type { Mailbox, RunClock } from "@estafet/common/clock";
import type { MqttClient } from "mqtt";

import {
  connection,
  hasOrder,
  hasTrigger,
  type Header,
  orderMessage,
  protocolVersion,
  reportOf,
  stateRequestMessage,
  timestampOf,
  triggerMessage,
  vehicleState,
  type VehicleState,
} from "./vda5050.js";
import type { VehicleLink, VehicleListener, VehicleOrder } from "./vehicles.js";

/** The time between two tries to send the same message, in milliseconds of real time. */
const REPEAT_MS = 2000;

/** How long a vehicle can be silent when it must answer, in milliseconds of real time. */
const LOST_MS = 30_000;

export interface MqttLinkSettings {
  readonly client: MqttClient;
  /** The vendor of each vehicle. */
  readonly vehicles: ReadonlyMap<string, string>;
  readonly clock: RunClock;
  readonly mailbox: Mailbox;
  readonly warn: (message: string) => void;
  readonly repeatMs?: number;
  readonly lostMs?: number;
}

/** What the link knows about one vehicle. */
interface Peer {
  readonly name: string;
  readonly topic: string;
  readonly vendor: string;
  order?: VehicleOrder;
  /** Sends the last message again until the vehicle has it. */
  repeat?: NodeJS.Timeout;
  isReceived?: (state: VehicleState) => boolean;
  /** Ends when the vehicle is silent for too long. */
  silence?: NodeJS.Timeout;
}

/** The connection to all vehicles through the MQTT broker. See api/vda5050/README.md. */
export class MqttVehicleLink implements VehicleLink {
  readonly #settings: MqttLinkSettings;
  readonly #peers: ReadonlyMap<string, Peer>;
  /** How many messages each topic had. */
  readonly #headerIds = new Map<string, number>();
  #listener: VehicleListener | undefined;

  constructor(settings: MqttLinkSettings) {
    this.#settings = settings;
    this.#peers = new Map(
      [...settings.vehicles].map(([name, vendor]) => {
        const topic = `vda5050/v3/${vendor}/${name}`;
        return [name, { name, vendor, topic }];
      }),
    );
  }

  /** Gives all news to the listener from now on. */
  async open(listener: VehicleListener): Promise<void> {
    this.#listener = listener;
    const { client } = this.#settings;
    client.on("message", (topic, payload) => {
      this.#onMessage(topic, payload);
    });
    for (const peer of this.#peers.values()) {
      this.#expectAnswer(peer, "The vehicle is not connected.");
      await client.subscribeAsync(`${peer.topic}/connection`, { qos: 1 });
      await client.subscribeAsync(`${peer.topic}/state`, { qos: 0 });
    }
  }

  close(): void {
    this.#listener = undefined;
    for (const peer of this.#peers.values()) {
      clearInterval(peer.repeat);
      clearTimeout(peer.silence);
    }
  }

  drive(vehicle: string, order: VehicleOrder): void {
    const peer = this.#peerOf(vehicle);
    peer.order = order;
    this.#send(
      peer,
      "order",
      (header) => orderMessage(header, order),
      (state) => hasOrder(state, order),
    );
  }

  release(vehicle: string, order: VehicleOrder): void {
    this.#send(
      this.#peerOf(vehicle),
      "instantActions",
      (header) => triggerMessage(header, order),
      (state) => hasTrigger(state, order),
    );
  }

  #send(
    peer: Peer,
    name: "order" | "instantActions",
    contentWith: (header: Header) => object,
    isReceived: (state: VehicleState) => boolean,
  ): void {
    const { client, clock, mailbox, repeatMs = REPEAT_MS } = this.#settings;
    const topic = `${peer.topic}/${name}`;
    const publish = (): void => {
      const headerId = (this.#headerIds.get(topic) ?? 0) + 1;
      this.#headerIds.set(topic, headerId);
      const content = contentWith({
        headerId,
        timestamp: timestampOf(clock.now),
        version: protocolVersion,
        manufacturer: peer.vendor,
        serialNumber: peer.name,
      });
      mailbox.countSent(peer.name);
      client.publish(topic, JSON.stringify(content), { qos: 0 });
    };
    clearInterval(peer.repeat);
    peer.isReceived = isReceived;
    peer.repeat = setInterval(publish, repeatMs);
    this.#expectAnswer(peer, "The vehicle does not answer.");
    publish();
  }

  #expectAnswer(peer: Peer, problem: string): void {
    clearTimeout(peer.silence);
    peer.silence = setTimeout(() => {
      clearInterval(peer.repeat);
      this.#listener?.onLost(peer.name, problem);
    }, this.#settings.lostMs ?? LOST_MS);
  }

  #onMessage(topic: string, payload: Buffer): void {
    const { clock, mailbox, warn } = this.#settings;
    const peer = [...this.#peers.values()].find((other) => topic.startsWith(`${other.topic}/`));
    if (peer === undefined) {
      return;
    }
    // The clock stands still until the fleet manager did the work of the message.
    const hold = clock.hold();
    if (topic.endsWith("/state")) {
      mailbox.countReceived(peer.name);
      const state = vehicleState.safeParse(parseJson(payload));
      if (state.success) {
        this.#onState(peer, state.data);
      } else {
        warn(`A state of ${peer.name} is not valid: ${state.error.message}`);
      }
    } else {
      const content = connection.safeParse(parseJson(payload));
      if (content.success && content.data.connectionState === "ONLINE") {
        this.#onConnected(peer);
      } else {
        warn(`The vehicle ${peer.name} has no connection.`);
        this.#expectAnswer(peer, "The vehicle lost its connection.");
      }
    }
    hold.release();
  }

  /** Gets the state of a vehicle that connected. It can be a different one than before. */
  #onConnected(peer: Peer): void {
    if (peer.isReceived === undefined) {
      this.#send(peer, "instantActions", stateRequestMessage, () => true);
    } else {
      // The link sends an other message again and again, and the answer is also a state.
      this.#expectAnswer(peer, "The vehicle does not answer.");
    }
  }

  #onState(peer: Peer, state: VehicleState): void {
    if (peer.isReceived === undefined || peer.isReceived(state)) {
      clearInterval(peer.repeat);
      clearTimeout(peer.silence);
      delete peer.isReceived;
    }
    this.#listener?.onReport(peer.name, reportOf(state, peer.order));
  }

  #peerOf(vehicle: string): Peer {
    const peer = this.#peers.get(vehicle);
    if (peer === undefined) {
      throw new Error(`The fleet has no vehicle ${vehicle}.`);
    }
    return peer;
  }
}

/** Returns undefined when the message is not JSON. The check of the contents then fails. */
function parseJson(payload: Buffer): unknown {
  try {
    return JSON.parse(payload.toString("utf8"));
  } catch {
    return undefined;
  }
}
