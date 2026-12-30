import { createServer, type Server, type ServerResponse } from "node:http";
import type { AddressInfo } from "node:net";
import { text } from "node:stream/consumers";
import { afterEach, beforeEach, describe, expect, it } from "vitest";
import { exampleRun } from "./example-run.js";
import { connectScheduler } from "./run-source.js";

/** The page speaks GraphQL over HTTP and server-sent events with a server of the test. */
describe("connectScheduler", () => {
  let answer: (response: ServerResponse) => void = () => undefined;
  let server: Server;
  let url = "";
  let lastRequest = "";
  const signal = new AbortController().signal;

  beforeEach(async () => {
    server = createServer((request, response) => {
      void text(request).then((body) => {
        lastRequest = body;
        answer(response);
      });
    });
    await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
    url = `http://127.0.0.1:${String((server.address() as AddressInfo).port)}/graphql`;
  });
  afterEach(() => {
    server.closeAllConnections();
    server.close();
  });

  function answerRun(data: unknown): void {
    answer = (response) => {
      response.setHeader("content-type", "application/json").end(JSON.stringify({ data }));
    };
  }

  it("reads the run", async () => {
    answerRun({ run: exampleRun });

    expect(await connectScheduler(url).readRun(signal)).toEqual(exampleRun);
  });

  it("does not accept a run that the page cannot show", async () => {
    answerRun({ run: { ...exampleRun, state: "FLYING" } });

    await expect(connectScheduler(url).readRun(signal)).rejects.toThrow("state");
  });

  it.each([
    [
      { part: "B5", refusal: null },
      { kind: "released", part: "B5" },
    ],
    [
      { part: null, refusal: "There is no spare part of the type B." },
      { kind: "refused", reason: "There is no spare part of the type B." },
    ],
  ])("releases a spare part, or tells why there is none", async (releasePart, release) => {
    answerRun({ releasePart });

    expect(await connectScheduler(url).releasePart("B")).toEqual(release);
    expect(JSON.parse(lastRequest)).toMatchObject({ variables: { type: "B" } });
  });

  it("tells that a release failed when the scheduler refuses the page", async () => {
    answer = (response) => {
      response.writeHead(403).end();
    };

    expect(await connectScheduler(url).releasePart("B")).toEqual({ kind: "failed" });
  });

  it("tells that a release failed when there is no scheduler", async () => {
    expect(await connectScheduler("http://127.0.0.1:1/").releasePart("B")).toEqual({
      kind: "failed",
    });
  });

  it("tells about each change until the connection ends", async () => {
    answer = (response) => {
      response.setHeader("content-type", "text/event-stream");
      response.write('event: next\ndata: {"data":{"runEvents":{"kind":"CONNECTED"}}}\n\n');
      response.write('event: next\ndata: {"data":{"runEvents":{"kind":"NEW_PLAN"}}}\n\n');
      response.end("event: complete\ndata:\n\n");
    };
    let changes = 0;

    await connectScheduler(url).watchChanges(() => {
      changes += 1;
      return Promise.resolve();
    }, signal);

    expect(changes).toBe(2);
  });

  it("closes the connection after the stop", async () => {
    const stop = new AbortController();
    const closed = new Promise((resolve) => {
      answer = (response) => {
        response.setHeader("content-type", "text/event-stream");
        response.write('event: next\ndata: {"data":{"runEvents":{"kind":"CONNECTED"}}}\n\n');
        response.on("close", resolve);
      };
    });

    await connectScheduler(url)
      .watchChanges(() => {
        stop.abort();
        return Promise.resolve();
      }, stop.signal)
      .catch(() => undefined);

    await closed;
  });
});
