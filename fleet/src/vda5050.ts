import { z } from "zod";

import type { Point } from "./geometry.js";
import type { Dock } from "./roads.js";
import type { VehicleOrder, VehicleReport } from "./vehicles.js";

// The messages of the vehicles. See api/vda5050/. The names are those of the standard.

export const protocolVersion = "3.0.1";

/** All points of the factory are on one map. */
const MAP = "factory";

const actionStatus = z.enum([
  "WAITING",
  "INITIALIZING",
  "RUNNING",
  "PAUSED",
  "RETRIABLE",
  "FINISHED",
  "FAILED",
]);

/** The fields of a state that the fleet manager reads. A vehicle can send more. */
export const vehicleState = z.object({
  orderId: z.string(),
  lastNodeSequenceId: z.int().min(0),
  nodeStates: z.array(z.unknown()),
  edgeStates: z.array(z.unknown()),
  loads: z.array(z.object({ loadId: z.string().optional() })).default([]),
  actionStates: z.array(z.object({ actionId: z.string(), actionStatus })),
  instantActionStates: z.array(z.object({ actionId: z.string(), actionStatus })),
  errors: z.array(
    z.object({
      errorType: z.string(),
      errorLevel: z.enum(["WARNING", "URGENT", "CRITICAL", "FATAL"]),
      errorDescription: z.string().optional(),
      errorReferences: z
        .array(z.object({ referenceKey: z.string(), referenceValue: z.string() }))
        .default([]),
    }),
  ),
});

export type VehicleState = z.infer<typeof vehicleState>;

export const connection = z.object({
  connectionState: z.enum(["ONLINE", "OFFLINE", "HIBERNATING", "CONNECTION_BROKEN"]),
});

/** The first fields of each message. */
export interface Header {
  readonly headerId: number;
  readonly timestamp: string;
  readonly version: string;
  readonly manufacturer: string;
  readonly serialNumber: string;
}

/** The time on the clock of the run as text. The run starts in the year 1970. */
export function timestampOf(seconds: number): string {
  return new Date(Math.round(seconds * 1000)).toISOString();
}

/** The path, and the wait for the trigger at its end. */
export function orderMessage(header: Header, order: VehicleOrder): object {
  const { id, way, start, end } = order;
  const last = way.points.length - 1;
  const names = way.points.map((_, index) =>
    index === last ? end.name : index === 0 ? start.name : `${id}-point-${index.toString()}`,
  );
  return {
    ...header,
    orderId: id,
    orderUpdateId: 0,
    nodes: way.points.map((point, index) => ({
      nodeId: names[index],
      sequenceId: 2 * index,
      released: true,
      nodePosition: {
        ...{ x: point.x, y: point.y, mapId: MAP },
        ...(index === last && { theta: directionIn(end) }),
      },
      actions: index === last ? [waitAction(order)] : [],
    })),
    edges: way.points.slice(1).map((_, index) => ({
      edgeId: `${id}-edge-${(index + 1).toString()}`,
      sequenceId: 2 * index + 1,
      released: true,
      orientationType: "TANGENTIAL",
      // The vehicle drives back out of the dock.
      orientation: index === 0 ? Math.PI : 0,
      actions: [],
    })),
  };
}

export function triggerMessage(header: Header, order: VehicleOrder): object {
  return instantAction(header, "trigger", triggerId(order));
}

/** Asks for a state. A vehicle sends no state before the first message of the fleet manager. */
export function stateRequestMessage(header: Header): object {
  return instantAction(header, "stateRequest", `state-request-${header.headerId.toString()}`);
}

/** Tells if a vehicle got an order. It can also refuse the order. */
export function hasOrder(state: VehicleState, order: VehicleOrder): boolean {
  return state.orderId === order.id || refusalOf(state, "orderId", order.id) !== undefined;
}

export function hasTrigger(state: VehicleState, order: VehicleOrder): boolean {
  const id = triggerId(order);
  return (
    state.instantActionStates.some(({ actionId }) => actionId === id) ||
    refusalOf(state, "actionId", id) !== undefined
  );
}

/** Reads the meaning of a state. `order` is the last order for the vehicle. */
export function reportOf(state: VehicleState, order: VehicleOrder | undefined): VehicleReport {
  const actions = state.actionStates.map((action) => action.actionStatus);
  const error =
    state.errors.find(({ errorLevel }) => errorLevel === "CRITICAL" || errorLevel === "FATAL") ??
    (order && refusalOf(state, "orderId", order.id)) ??
    (order && refusalOf(state, "actionId", triggerId(order)));
  return {
    order: state.orderId,
    lastPoint: state.lastNodeSequenceId / 2,
    waits: state.nodeStates.length === 0 && actions.includes("RUNNING"),
    isIdle:
      state.nodeStates.length === 0 &&
      state.edgeStates.length === 0 &&
      actions.every((status) => status === "FINISHED" || status === "FAILED"),
    load: state.loads[0] && (state.loads[0].loadId ?? "without a name"),
    problem: error && (error.errorDescription ?? error.errorType),
  };
}

function refusalOf(
  state: VehicleState,
  key: "orderId" | "actionId",
  value: string,
): VehicleState["errors"][number] | undefined {
  return state.errors.find(({ errorReferences }) =>
    errorReferences.some(
      ({ referenceKey, referenceValue }) => referenceKey === key && referenceValue === value,
    ),
  );
}

function instantAction(header: Header, actionType: string, actionId: string): object {
  return { ...header, actions: [{ actionType, actionId, blockingType: "NONE" }] };
}

function triggerId({ id }: VehicleOrder): string {
  return `${id}-trigger`;
}

function waitAction({ id }: VehicleOrder): object {
  return {
    actionType: "waitForTrigger",
    actionId: `${id}-wait`,
    blockingType: "HARD",
    actionParameters: [{ key: "triggerType", value: ["FLEET_CONTROL"] }],
  };
}

/** The standard permits only directions between -π and π. */
function directionIn({ turn }: Dock): number {
  const unit: Point = { x: Math.cos(turn), y: Math.sin(turn) };
  return Math.atan2(unit.y, unit.x);
}
