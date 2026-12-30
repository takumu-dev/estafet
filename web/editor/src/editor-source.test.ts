import { readFileSync } from "node:fs";
import { createServer, type Server } from "node:http";
import type { AddressInfo } from "node:net";
import { text } from "node:stream/consumers";
import { buildSchema, graphql } from "graphql";
import { afterEach, beforeEach, describe, expect, it } from "vitest";
import { z } from "zod";
import { connectEditor, type EditorSource } from "./editor-source.js";
import { exampleCheck, exampleFactory, exampleProducts } from "./example-factory.js";

const schemaFile = new URL("../../../api/factory-editor/schema.graphql", import.meta.url);
const requestSchema = z.object({ query: z.string(), variables: z.record(z.string(), z.unknown()) });

/** The page speaks with a server of the test that has the real schema. */
describe("connectEditor", () => {
  const schema = buildSchema(readFileSync(schemaFile, "utf8"));
  let functions: Record<string, unknown> = {};
  let status = 200;
  let server: Server;
  let source: EditorSource;

  beforeEach(async () => {
    status = 200;
    server = createServer((request, response) => {
      void text(request).then(async (body) => {
        const { query, variables } = requestSchema.parse(JSON.parse(body));
        const answer = await graphql({
          schema,
          source: query,
          rootValue: functions,
          variableValues: variables,
        });
        response.statusCode = status;
        response.end(status === 200 ? JSON.stringify(answer) : "The request is too large.");
      });
    });
    await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
    const { port } = server.address() as AddressInfo;
    source = connectEditor(`http://127.0.0.1:${String(port)}/graphql`);
  });
  afterEach(() => {
    server.closeAllConnections();
    server.close();
  });

  it("reads the factories and the products", async () => {
    const factories = [{ name: "standard", isReadOnly: true }];
    functions = { factories, products: exampleProducts };

    expect(await source.readFactories()).toEqual(factories);
    expect(await source.readProducts()).toEqual(exampleProducts);
  });

  it("opens a factory with all its fields, also with those that it does not know", async () => {
    const content = { ...exampleFactory, color: { of: ["the", "floor"] } };
    functions = {
      factory: ({ name }: { name: string }) => ({
        name,
        isReadOnly: false,
        revision: "r1",
        content,
        problems: [],
      }),
    };

    expect(await source.openFactory("mine")).toEqual({
      kind: "factory",
      factory: content,
      revision: "r1",
    });
  });

  it("tells why it cannot open a factory", async () => {
    functions = {
      factory: {
        name: "mine",
        isReadOnly: false,
        revision: "r1",
        content: null,
        problems: ["No."],
      },
    };
    expect(await source.openFactory("mine")).toEqual({ kind: "problems", problems: ["No."] });

    functions = { factory: null };
    expect(await source.openFactory("mine")).toEqual({
      kind: "problems",
      problems: ["There is no factory with the name mine."],
    });
  });

  it("checks a factory", async () => {
    let received: unknown;
    const check = exampleCheck(exampleFactory);
    functions = {
      checkFactory: ({ factory }: { factory: unknown }) => {
        received = factory;
        return check;
      },
    };

    expect(await source.checkFactory(exampleFactory)).toEqual(check);
    expect(received).toEqual(exampleFactory);
  });

  it("saves a factory, or returns the errors", async () => {
    const received: unknown[] = [];
    const errors = [{ text: "It is wrong.", paths: ["$.areas"] }];
    let answer: unknown = { revision: null, errors };
    functions = {
      saveFactory: (input: unknown) => {
        received.push(input);
        return answer;
      },
    };

    expect(await source.saveFactory("mine", exampleFactory, undefined)).toEqual({
      kind: "refused",
      errors,
    });
    answer = { revision: "r2", errors: [] };
    expect(await source.saveFactory("mine", exampleFactory, "r1")).toEqual({
      kind: "saved",
      revision: "r2",
    });
    expect(received).toEqual([
      { name: "mine", factory: exampleFactory },
      { name: "mine", factory: exampleFactory, revision: "r1" },
    ]);
  });

  it("gives the reason of a failed request", async () => {
    functions = {
      products: () => {
        throw new Error("The disk is broken.");
      },
    };
    await expect(source.readProducts()).rejects.toThrow("The disk is broken.");

    status = 413;
    await expect(source.readProducts()).rejects.toThrow("The request is too large.");
  });
});
