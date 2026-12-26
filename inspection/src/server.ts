import Fastify, { type FastifyInstance, type FastifyServerOptions, LogController } from "fastify";
import { z } from "zod";

import type { components } from "./generated/inspection-api.js";
import type { Inspection, Inspections } from "./inspections.js";

type InspectionMessage = components["schemas"]["Inspection"];
type RefusalMessage = components["schemas"]["Refusal"];

const orderNumber = z.int().min(1).max(2_147_483_647);
const newInspection = z.strictObject({
  order: orderNumber,
  part: z.string().min(1),
  program: z.int().min(1),
}) satisfies z.ZodType<components["schemas"]["NewInspection"]>;

/** An error of Fastify about a wrong request. */
const httpError = z.object({ statusCode: z.int() });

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

function notValid(error: z.ZodError): RefusalMessage {
  return { reason: "not_valid", message: z.prettifyError(error) };
}

/** Makes the REST server of the machine. See api/inspection/openapi.yaml. */
export function createServer(
  inspections: Inspections,
  logger: NonNullable<FastifyServerOptions["logger"]> = false,
): FastifyInstance {
  // The scheduler reads the state each second, so a log line for each request is too much.
  const server = Fastify({
    logger,
    logController: new LogController({ disableRequestLogging: true }),
  });

  server.setErrorHandler(async (error, request, reply) => {
    const known = httpError.safeParse(error);
    const status = known.success ? known.data.statusCode : 500;
    if (status >= 500) {
      request.log.error(error);
    }
    const refusal: RefusalMessage =
      status < 500
        ? { reason: "not_valid", message: "The body is not JSON." }
        : { reason: "unavailable", message: "The inspection program has an error." };
    await reply.status(status < 500 ? 400 : 503).send(refusal);
  });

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
    const order = z.coerce.number().pipe(orderNumber).safeParse(request.params.order);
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
