import { WSDL } from "soap";
import { z } from "zod";

import { wsdl } from "./generated/wsdl.js";

const namespace = "urn:estafet:storage:1";

/** The library puts the attributes of an element, and then also its text, into these keys. */
const attributesKey = "attributes";
const textKey = "$value";

const element = z.record(z.string(), z.unknown());
const envelope = z.object({ Body: element });

/** A request to do one operation of the definition. */
export interface Request {
  readonly operation: string;
  /** The text of each field. */
  readonly fields: Readonly<Record<string, unknown>>;
}

/** Reads and writes the SOAP 1.1 messages of the definition. */
export class Messages {
  readonly #definition = new WSDL(wsdl, "", {});

  constructor() {
    // The library does not read this option from its constructor.
    this.#definition.options.attributesKey = attributesKey;
  }

  /** Reads a request. The result is undefined for text that is not such a message. */
  readRequest(xml: string): Request | undefined {
    let message: unknown;
    try {
      message = this.#definition.xmlToObject(xml);
    } catch {
      return undefined;
    }
    const known = envelope.safeParse(message);
    const body = known.success ? withoutAttributes(known.data.Body) : [];
    const [first] = body;
    if (first === undefined || body.length > 1) {
      return undefined;
    }
    const [operation, content] = first;
    const fields = withoutAttributes(element.safeParse(content).data ?? {});
    return {
      operation,
      fields: Object.fromEntries(fields.map(([name, value]) => [name, textOf(value)])),
    };
  }

  /** Writes the answer to a request. */
  writeResponse(operation: string, fields: object): string {
    const name = `${operation}Response`;
    return envelopeOf(this.#definition.objectToDocumentXML(name, fields, "storage", namespace));
  }

  /** Writes a refusal as a fault. The message is a sentence for people. */
  writeFault(reason: string, message: string, cause: "client" | "server"): string {
    const fault = {
      faultcode: cause === "client" ? "soap:Client" : "soap:Server",
      faultstring: message,
      detail: { Refusal: { [attributesKey]: { xmlns: namespace }, reason } },
    };
    return envelopeOf(this.#definition.objectToDocumentXML("soap:Fault", fault, ""));
  }
}

function envelopeOf(body: unknown): string {
  return (
    '<?xml version="1.0" encoding="utf-8"?>' +
    '<soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">' +
    `<soap:Body>${String(body)}</soap:Body></soap:Envelope>`
  );
}

function withoutAttributes(content: Record<string, unknown>): [string, unknown][] {
  return Object.entries(content).filter(([name]) => name !== attributesKey);
}

/** An element with attributes, for example with its type, is an object. */
function textOf(value: unknown): unknown {
  const known = element.safeParse(value);
  return known.success ? known.data[textKey] : value;
}
