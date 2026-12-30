import { createRestServer, notValid, orderInPath, orderNumber } from "@estafet/common/rest";
import type { FastifyInstance, FastifyReply, FastifyRequest, FastifyServerOptions } from "fastify";
import { z } from "zod";

import type { EventStream } from "./event-stream.js";
import type { FindResult, Fleet, Refusal, WorkResult } from "./fleet.js";
import type { components } from "./generated/fleet-api.js";
import type { Transport } from "./transports.js";

type TransportMessage = components["schemas"]["Transport"];
type RefusalMessage = components["schemas"]["Refusal"];

const newTransport = z.strictObject({
  order: orderNumber,
  part: z.string().min(1),
  start_area: z.string().min(1),
  end_area: z.string().min(1),
}) satisfies z.ZodType<components["schemas"]["NewTransport"]>;

const statusOf: Readonly<Record<Refusal["reason"], number>> = {
  unknown_area: 409,
  same_area: 409,
  wrong_state: 409,
  unknown_order: 404,
  unavailable: 503,
};

/** Returns the form of a transport in api/fleet/openapi.yaml. */
export function toMessage(transport: Transport): TransportMessage {
  const { order, part, startArea, endArea, acceptedAt, changedAt, state } = transport;
  const common = {
    ...{ order, part, start_area: startArea, end_area: endArea, state },
    accepted_at: acceptedAt,
    changed_at: changedAt,
  };
  if (transport.state === "accepted") {
    return common;
  }
  const { vehicle, dock } = transport;
  const used = {
    ...common,
    ...(vehicle !== undefined && { vehicle }),
    ...(dock !== undefined && { dock }),
  };
  switch (transport.state) {
    case "to_start":
    case "to_end":
      return { ...used, expected_arrival: transport.expectedArrival };
    case "at_start":
    case "loaded":
    case "at_end":
    case "unloaded":
    case "completed":
      return used;
    case "failed":
      return {
        ...used,
        failure: transport.failure,
        ...(transport.expectedArrival !== undefined && {
          expected_arrival: transport.expectedArrival,
        }),
      };
  }
}

/** Makes the REST server of the fleet manager. See api/fleet/openapi.yaml. */
export function createServer(
  fleet: Fleet,
  events: EventStream,
  logger: NonNullable<FastifyServerOptions["logger"]> = false,
): FastifyInstance {
  const server = createRestServer("fleet manager", logger);

  const refuse = async (
    request: FastifyRequest,
    reply: FastifyReply,
    { reason, message }: Refusal,
  ): Promise<FastifyReply> => {
    request.log.warn(message);
    const refusal: RefusalMessage = { reason, message };
    return reply.status(statusOf[reason]).send(refusal);
  };

  server.post("/transports", async (request, reply) => {
    const body = newTransport.safeParse(request.body);
    if (!body.success) {
      return reply.status(400).send(notValid(body.error));
    }
    const { order, part, start_area: startArea, end_area: endArea } = body.data;
    const result = fleet.start({ order, part, startArea, endArea });
    if (result.kind === "refused") {
      return refuse(request, reply, result);
    }
    return reply.status(result.kind === "started" ? 201 : 200).send(toMessage(result.transport));
  });

  /** Reads the number in the path, and gives the answer of the fleet. */
  const answer = async (
    request: FastifyRequest<{ Params: { order: string } }>,
    reply: FastifyReply,
    act: (order: number) => FindResult | WorkResult,
  ): Promise<FastifyReply> => {
    const order = orderInPath.safeParse(request.params.order);
    if (!order.success) {
      return reply.status(400).send(notValid(order.error));
    }
    const result = act(order.data);
    if (result.kind === "refused") {
      return refuse(request, reply, result);
    }
    return reply.status(result.kind === "started" ? 202 : 200).send(toMessage(result.transport));
  };

  server.get<{ Params: { order: string } }>("/transports/:order", async (request, reply) =>
    answer(request, reply, (order) => fleet.find(order)),
  );
  server.post<{ Params: { order: string } }>("/transports/:order/loaded", async (request, reply) =>
    answer(request, reply, (order) => fleet.reportLoaded(order)),
  );
  server.post<{ Params: { order: string } }>(
    "/transports/:order/unloaded",
    async (request, reply) => answer(request, reply, (order) => fleet.reportUnloaded(order)),
  );

  server.get("/events", (_, reply) => {
    // From now on, the event stream writes the answer, and not Fastify.
    reply.hijack();
    events.add(reply.raw);
  });

  return server;
}
