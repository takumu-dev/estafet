import Fastify, { type FastifyInstance, type FastifyServerOptions, LogController } from "fastify";
import { z } from "zod";

/** The number that the scheduler gives to an order. */
export const orderNumber = z.int().min(1).max(2_147_483_647);

/** The number of an order in the path of a request. */
export const orderInPath = z.coerce.number().pipe(orderNumber);

/** An error of Fastify about a wrong request. */
const httpError = z.object({ statusCode: z.int() });

/** The answer to a request that does not have the correct form. */
export function notValid(error: z.ZodError): { reason: "not_valid"; message: string } {
  return { reason: "not_valid", message: z.prettifyError(error) };
}

/**
 * Makes a server without paths for the REST API of a device. Its answers to an error are the same
 * for all devices.
 *
 * @param device The name of the device in the message about an error of the program.
 */
export function createRestServer(
  device: string,
  logger: NonNullable<FastifyServerOptions["logger"]> = false,
): FastifyInstance {
  // The scheduler can read the state each second, so a log line for each request is too much.
  const server = Fastify({
    logger,
    logController: new LogController({ disableRequestLogging: true }),
  });
  server.setErrorHandler(async (error, request, reply) => {
    const known = httpError.safeParse(error);
    if (known.success && known.data.statusCode < 500) {
      return reply.status(400).send({ reason: "not_valid", message: "The body is not JSON." });
    }
    request.log.error(error);
    const message = `The ${device} has an error.`;
    return reply.status(503).send({ reason: "unavailable", message });
  });
  return server;
}
