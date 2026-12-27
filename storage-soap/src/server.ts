import { createRestServer, orderNumber } from "@estafet/common/rest";
import type { FastifyInstance, FastifyServerOptions } from "fastify";
import { type IService, listen } from "soap";
import { z } from "zod";

import { wsdl } from "./generated/wsdl.js";
import type { NewStorageOrder, StartResult, Storage, StorageOrder, Task } from "./storage.js";

const namespace = "urn:estafet:storage:1";

/** A request has a few short fields, so a large one is a mistake. */
const maxRequestBytes = 64 * 1024;

/** The library gives the text of each element. */
const digits = z.string().regex(/^\d+$/, "This is not a whole number from 1.").transform(Number);
const cellNumber = digits.pipe(z.int().min(1).max(2_147_483_647));
const newOrder = z.strictObject({
  order: digits.pipe(orderNumber),
  part: z.string().min(1),
  row: cellNumber,
  column: cellNumber,
});
const orderQuestion = z.strictObject({ order: digits.pipe(orderNumber) });

type Reason = Extract<StartResult, { kind: "refused" }>["reason"] | "unknown_order" | "not_valid";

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

/** An error that the library sends as a SOAP fault. */
class SoapFault extends Error {
  readonly Fault: object;

  constructor(reason: Reason, message: string) {
    super(message);
    const isMistakeOfClient = reason !== "unavailable";
    this.Fault = {
      faultcode: isMistakeOfClient ? "soap:Client" : "soap:Server",
      faultstring: message,
      detail: { Refusal: { attributes: { xmlns: namespace }, reason } },
      // SOAP 1.1 has this status for all faults.
      statusCode: 500,
    };
  }
}

/** Makes the SOAP server of the robot. See api/storage-soap/storage.wsdl. */
export function createServer(
  storage: Storage,
  logger: NonNullable<FastifyServerOptions["logger"]> = false,
): FastifyInstance {
  const server = createRestServer("storage robot", logger);

  const start = async (task: Task, message: unknown): Promise<object> => {
    const request: NewStorageOrder = { task, ...read(newOrder, message) };
    const { order, part } = request;
    const result = await storage.start(request);
    if (result.kind === "refused") {
      server.log.warn({ order, part }, result.message);
      throw new SoapFault(result.reason, result.message);
    }
    if (result.kind === "started") {
      server.log.info({ order, part }, `The robot starts to ${task} the part.`);
    }
    return toMessage(result.order);
  };

  const getOrder = (message: unknown): object => {
    const { order } = read(orderQuestion, message);
    const found = storage.get(order);
    if (found === undefined) {
      throw new SoapFault("unknown_order", `The order ${order.toString()} is unknown.`);
    }
    return toMessage(found);
  };

  /** Each error becomes a fault of the definition, also a mistake in this program. */
  const operation =
    (answer: (message: unknown) => object | Promise<object>) =>
    async (message: unknown): Promise<object> => {
      try {
        return await answer(message);
      } catch (error) {
        if (error instanceof SoapFault) {
          throw error;
        }
        server.log.error(error);
        throw new SoapFault("unavailable", "The storage robot has an error.");
      }
    };

  const service: IService = {
    StoragePort: {
      Store: operation((message) => start("store", message)),
      Retrieve: operation((message) => start("retrieve", message)),
      GetOrder: operation(getOrder),
    },
  };
  listen(server.server, {
    path: "/storage",
    services: { StorageService: service },
    xml: wsdl,
    maxRequestBodyBytes: maxRequestBytes,
    suppressStack: true,
    returnFault: true,
  });
  return server;
}

function read<Message>(schema: z.ZodType<Message>, message: unknown): Message {
  const result = schema.safeParse(message);
  if (!result.success) {
    throw new SoapFault("not_valid", z.prettifyError(result.error));
  }
  return result.data;
}
