import { createRestServer, notValid, orderInPath, orderNumber } from "@estafet/common/rest";
import type { FastifyInstance, FastifyServerOptions } from "fastify";
import { z } from "zod";

import type { components } from "./generated/inspection-api.js";
import type { Inspection, Inspections } from "./inspections.js";

type InspectionMessage = components["schemas"]["Inspection"];
type RefusalMessage = components["schemas"]["Refusal"];

const newInspection = z.strictObject({
  order: orderNumber,
  part: z.string().min(1),
  program: z.int().min(1),
}) satisfies z.ZodType<components["schemas"]["NewInspection"]>;

function toMessage(inspection: Inspection): InspectionMessage {
  const { order, part, program, state, acceptedAt } = inspection;
  const common = { order, part, program, state, accepted_at: acceptedAt };
  switch (inspection.state) {
    case "accepted":
    case "running":
      return common;
    case "done":
      return { ...common, result: inspection.result, ended_at: inspection.endedAt };
    case "failed":
      return { ...common, failure: inspection.failure, ended_at: inspection.endedAt };
  }
}

/** Makes the REST server of the machine. See api/inspection/openapi.yaml. */
export function createServer(
  inspections: Inspections,
  logger: NonNullable<FastifyServerOptions["logger"]> = false,
): FastifyInstance {
  const server = createRestServer("inspection program", logger);

  server.post("/inspections", async (request, reply) => {
    const body = newInspection.safeParse(request.body);
    if (!body.success) {
      return reply.status(400).send(notValid(body.error));
    }
    const { order, part } = body.data;
    const result = await inspections.start(body.data);
    if (result.kind === "refused") {
      const { reason, message } = result;
      request.log.warn({ order, part }, message);
      const refusal: RefusalMessage = { reason, message };
      return reply.status(reason === "unavailable" ? 503 : 409).send(refusal);
    }
    if (result.kind === "started") {
      request.log.info({ order, part }, "The inspection started.");
    }
    return reply.status(result.kind === "started" ? 201 : 200).send(toMessage(result.inspection));
  });

  server.get<{ Params: { order: string } }>("/inspections/:order", async (request, reply) => {
    const order = orderInPath.safeParse(request.params.order);
    if (!order.success) {
      return reply.status(400).send(notValid(order.error));
    }
    const inspection = inspections.get(order.data);
    if (inspection === undefined) {
      const refusal: RefusalMessage = {
        reason: "unknown_order",
        message: `The order ${order.data.toString()} is unknown.`,
      };
      return reply.status(404).send(refusal);
    }
    return reply.send(toMessage(inspection));
  });

  return server;
}
