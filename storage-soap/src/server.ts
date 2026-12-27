import { createRestServer } from "@estafet/common/rest";
import type { FastifyInstance, FastifyServerOptions } from "fastify";
import { z } from "zod";

import { wsdl } from "./generated/wsdl.js";
import { Messages } from "./messages.js";
import type { StartResult, Storage, StorageOrder, Task } from "./storage.js";

/** A request has a few short fields, so a large one is a mistake. */
const maxRequestKilobytes = 64;
const maxNumber = 2_147_483_647;

/** The errors of a field continue the sentence "The <name of the field> ...". */
const text = z.string({
  error: ({ input }) => (Array.isArray(input) ? "is there more than one time" : "is necessary"),
});
const wholeNumber = text
  .regex(/^\+?\d+$/, { error: `is not a whole number from 1 to ${maxNumber.toString()}` })
  .transform(Number)
  .refine((number) => number >= 1 && number <= maxNumber, {
    error: `is not a whole number from 1 to ${maxNumber.toString()}`,
  });
const newOrder = z.strictObject({
  order: wholeNumber,
  part: text,
  row: wholeNumber,
  column: wholeNumber,
});
const orderQuestion = z.strictObject({ order: wholeNumber });

type Reason = Extract<StartResult, { kind: "refused" }>["reason"] | "unknown_order" | "not_valid";

interface Refused {
  readonly kind: "refused";
  readonly reason: Reason;
  readonly message: string;
}
type Answer = { readonly kind: "done"; readonly order: StorageOrder } | Refused;

const contentType = "text/xml; charset=utf-8";

const requestError = z.object({ statusCode: z.int() });

const noMessage = refused("not_valid", "The request is not a SOAP 1.1 message.");

/** The fields of an order in the sequence of the definition. */
function toMessage(order: StorageOrder): object {
  const { order: number, task, part, row, column, state, acceptedAt } = order;
  const common = { order: number, task, part, row, column, state, acceptedAt };
  switch (order.state) {
    case "accepted":
    case "running":
      return common;
    case "done":
      return { ...common, endedAt: order.endedAt };
    case "failed":
      return { ...common, endedAt: order.endedAt, failure: order.failure };
  }
}

/** Makes the SOAP server of the robot. See api/storage-soap/storage.wsdl. */
export function createServer(
  storage: Storage,
  logger: NonNullable<FastifyServerOptions["logger"]> = false,
): FastifyInstance {
  const server = createRestServer("storage robot", logger);
  const messages = new Messages();

  const start =
    (task: Task) =>
    async (fields: unknown): Promise<Answer> => {
      const request = read(newOrder, fields);
      if (request.kind === "refused") {
        return request;
      }
      const { order, part } = request.fields;
      const result = await storage.start({ task, ...request.fields });
      switch (result.kind) {
        case "refused":
          server.log.warn({ order, part }, result.message);
          return result;
        case "started":
          server.log.info({ order, part }, `The robot starts to ${task} the part.`);
          return { kind: "done", order: result.order };
        case "known":
          return { kind: "done", order: result.order };
      }
    };

  const getOrder = (fields: unknown): Answer => {
    const request = read(orderQuestion, fields);
    if (request.kind === "refused") {
      return request;
    }
    const { order: number } = request.fields;
    const order = storage.get(number);
    return order === undefined
      ? refused("unknown_order", `The order ${number.toString()} is unknown.`)
      : { kind: "done", order };
  };

  const operations = new Map<string, (fields: unknown) => Answer | Promise<Answer>>([
    ["Store", start("store")],
    ["Retrieve", start("retrieve")],
    ["GetOrder", getOrder],
  ]);

  /** An error of Fastify is about the request. All others are mistakes in this program. */
  const refusalOf = (error: unknown): Refused => {
    const status = requestError.safeParse(error).data?.statusCode ?? 500;
    if (status === 413) {
      const limit = maxRequestKilobytes.toString();
      return refused("not_valid", `The request is larger than ${limit} kB.`);
    }
    if (status < 500) {
      return noMessage;
    }
    server.log.error(error);
    return refused("unavailable", "The storage robot has an error.");
  };

  const answer = async (body: unknown): Promise<{ status: number; message: string }> => {
    const request = typeof body === "string" ? messages.readRequest(body) : undefined;
    const operation = operations.get(request?.operation ?? "");
    if (request === undefined || operation === undefined) {
      return fault(noMessage);
    }
    const result = await operation(request.fields);
    return result.kind === "refused"
      ? fault(result)
      : {
          status: 200,
          message: messages.writeResponse(request.operation, toMessage(result.order)),
        };
  };

  const fault = ({ reason, message }: Refused): { status: number; message: string } => ({
    // SOAP 1.1 has this status for all faults.
    status: 500,
    message: messages.writeFault(reason, message, reason === "unavailable" ? "server" : "client"),
  });

  // The type of the content has no effect, because the robot reads only SOAP.
  server.removeAllContentTypeParsers();
  server.addContentTypeParser("*", { parseAs: "string" }, (_request, body, done) => {
    done(null, body);
  });

  server.post(
    "/storage",
    {
      bodyLimit: maxRequestKilobytes * 1024,
      // Each error becomes a fault of the definition, also a mistake in this program.
      errorHandler: (error, _request, reply) => {
        const { status, message } = fault(refusalOf(error));
        void reply.status(status).type(contentType).send(message);
      },
    },
    async (request, reply) => {
      const { status, message } = await answer(request.body);
      return reply.status(status).type(contentType).send(message);
    },
  );

  server.get<{ Querystring: Record<string, unknown> }>("/storage", (request, reply) => {
    if (Object.keys(request.query).some((name) => name.toLowerCase() === "wsdl")) {
      void reply.type(contentType).send(wsdl);
    } else {
      reply.callNotFound();
    }
  });
  return server;
}

function refused(reason: Reason, message: string): Refused {
  return { kind: "refused", reason, message };
}

function read<Fields>(
  schema: z.ZodType<Fields>,
  fields: unknown,
): { readonly kind: "valid"; readonly fields: Fields } | Refused {
  const result = schema.safeParse(fields);
  if (result.success) {
    return { kind: "valid", fields: result.data };
  }
  const mistakes = result.error.issues.map((issue) =>
    issue.code === "unrecognized_keys"
      ? `The field ${issue.keys.join(", ")} is unknown.`
      : `The ${issue.path.join(".")} ${issue.message}.`,
  );
  return refused("not_valid", ["The request is not valid.", ...mistakes].join(" "));
}
