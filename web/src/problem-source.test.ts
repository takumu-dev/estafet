import { readFileSync } from "node:fs";
import { createServer, type Server } from "node:http";
import type { AddressInfo } from "node:net";
import { text } from "node:stream/consumers";
import { Ajv2020 } from "ajv/dist/2020.js";
import { afterEach, beforeEach, describe, expect, it } from "vitest";
import { parse } from "yaml";
import { connectWorld } from "./problem-source.js";

const definition = parse(
  readFileSync(new URL("../../api/problems/openapi.yaml", import.meta.url), "utf8"),
) as object;
const ajv = new Ajv2020({ strict: false }).addSchema(definition, "api");

const problem = {
  number: 1,
  device: "cnc-1",
  kind: "slow",
  seconds: 180,
  reportedAt: 12.5,
  startedAt: null,
  state: "waiting",
};

/** The page speaks HTTP with a server of the test. */
describe("connectWorld", () => {
  let status = 200;
  let body: unknown;
  let server: Server;
  let url = "";
  let requests: unknown[] = [];
  const signal = new AbortController().signal;

  beforeEach(async () => {
    requests = [];
    server = createServer((request, response) => {
      void text(request).then((content) => {
        requests.push([request.method, request.headers["content-type"], content]);
        response.statusCode = status;
        response.end(typeof body === "string" ? body : JSON.stringify(body));
      });
    });
    await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
    url = `http://127.0.0.1:${String((server.address() as AddressInfo).port)}/problems`;
  });
  afterEach(() => {
    server.closeAllConnections();
    server.close();
  });

  it("has examples that obey the definition of the interface", () => {
    expect(ajv.validate({ $ref: "api#/components/schemas/Problem" }, problem)).toBe(true);
    const list = {
      possible: [{ device: "cnc-1", kind: "slow", seconds: 180 }],
      problems: [problem],
    };
    expect(ajv.validate({ $ref: "api#/components/schemas/Problems" }, list)).toBe(true);
    const request = { $ref: "api#/components/schemas/NewProblem" };
    expect(ajv.validate(request, { device: "cnc-1" })).toBe(true);
  });

  it("reads the problems", async () => {
    status = 200;
    body = { possible: [{ device: "cnc-1", kind: "slow", seconds: 180 }], problems: [problem] };

    expect(await connectWorld(url).readProblems(signal)).toEqual(body);
  });

  it.each([
    [404, ""],
    [502, "<html>Bad Gateway</html>"],
    [200, { possible: [], problems: [{ ...problem, state: "flying" }] }],
  ])("does not accept an answer that the page cannot show", async (code, content) => {
    status = code;
    body = content;

    await expect(connectWorld(url).readProblems(signal)).rejects.toThrow();
  });

  it("makes a problem", async () => {
    status = 201;
    body = problem;

    expect(await connectWorld(url).makeProblem("cnc-1")).toEqual({ kind: "made", problem });
    expect(requests).toEqual([["POST", "application/json", '{"device":"cnc-1"}']]);
  });

  it.each([
    [409, { message: "The device cnc-1 has a problem now." }, "refused"],
    [502, "<html>Bad Gateway</html>", "failed"],
    [500, problem, "failed"],
  ])("tells when there is no new problem", async (code, content, kind) => {
    status = code;
    body = content;

    expect(await connectWorld(url).makeProblem("cnc-1")).toMatchObject({ kind });
  });

  it("fails when nobody answers", async () => {
    server.close();
    server.closeAllConnections();

    expect(await connectWorld(url).makeProblem("cnc-1")).toEqual({ kind: "failed" });
  });
});
