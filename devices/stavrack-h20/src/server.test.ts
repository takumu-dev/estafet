// The robot obeys api/storage-soap/storage.wsdl and the rules that are the same for all devices.
import { readFileSync } from "node:fs";
import { type AddressInfo, connect } from "node:net";

import { RunClock } from "@estafet/common/clock";
import type { FastifyInstance } from "fastify";
import { afterEach, beforeEach, expect, test } from "vitest";

import { createServer } from "./server.js";
import { type PlaceContent, Storage, type Unavailable } from "./storage.js";

const rack = {
  incoming: "storage-in",
  outgoing: "storage-out",
  cells: [
    { place: "storage-2-1", row: 2, column: 1 },
    { place: "storage-1-3", row: 1, column: 3 },
    { place: "storage-2-3", row: 2, column: 3 },
    { place: "storage-1-1", row: 1, column: 1 },
  ],
};

const instance = "http://www.w3.org/2001/XMLSchema-instance";

let clock: RunClock;
let parts: Map<string, string>;
let away: Unavailable | undefined;
/** The program has a mistake. */
let breaks: boolean;
let moves: string[];
let storage: Storage;
let server: FastifyInstance;
let address: string;

beforeEach(async () => {
  clock = new RunClock();
  clock.advanceTo(5);
  parts = new Map([["storage-in", "B1"]]);
  away = undefined;
  breaks = false;
  moves = [];
  const places = {
    readPart: (place: string): Promise<PlaceContent | Unavailable> => {
      if (breaks) {
        return Promise.reject(new Error("A mistake."));
      }
      const name = parts.get(place);
      return Promise.resolve(
        away ?? (name === undefined ? { kind: "empty" } : { kind: "part", name }),
      );
    },
  };
  storage = new Storage(clock, rack, places, async (part, origin, target, hold) => {
    moves.push(`${part}: ${origin} to ${target}`);
    await hold.waitUntil(25);
    return { state: "done" };
  });
  server = createServer(storage);
  await server.listen({ host: "127.0.0.1", port: 0 });
  address = `http://127.0.0.1:${(server.server.address() as AddressInfo).port.toString()}/storage`;
});

afterEach(async () => {
  await server.close();
});

function example(name: string): string {
  return readFileSync(
    new URL(`../../../api/storage-soap/examples/${name}.xml`, import.meta.url),
    "utf8",
  );
}

/** The text without the spaces between the elements and without the prefixes, which have no meaning. */
function meaning(xml: string): string {
  return xml
    .replace(/<\?xml.*?\?>/, "")
    .replaceAll(/\s+xmlns(:\w+)?="[^"]*"/g, "")
    .replaceAll(/(<\/?)\w+:/g, "$1")
    .replaceAll(/>\s+</g, "><")
    .trim();
}

async function send(operation: string, body: string): Promise<{ status: number; body: string }> {
  const response = await fetch(address, {
    method: "POST",
    headers: {
      "content-type": "text/xml; charset=utf-8",
      soapaction: `"urn:estafet:storage:1/${operation}"`,
    },
    body,
  });
  return { status: response.status, body: await response.text() };
}

/** The reason and the sentence of a refusal. */
async function refusal(operation: string, body: string): Promise<(string | undefined)[]> {
  const answer = await send(operation, body);
  expect(answer.status).toBe(500);
  return [
    /<(?:\w+:)?reason>(.*?)</.exec(answer.body)?.[1],
    /<faultstring>(.*?)</.exec(answer.body)?.[1],
  ];
}

async function moveClockTo(time: number): Promise<void> {
  clock.advanceTo(time);
  await new Promise(setImmediate);
}

test("a part goes from the transfer place into the cell of the order", async () => {
  const answer = await send("Store", example("store"));

  expect(answer.status).toBe(200);
  expect(meaning(answer.body)).toBe(meaning(example("store-accepted")));
  expect(moves).toEqual(["B1: storage-in to storage-2-3"]);
  expect(meaning((await send("GetOrder", example("get-order"))).body)).toBe(
    meaning(example("running")),
  );

  await moveClockTo(25);
  expect(meaning((await send("GetOrder", example("get-order"))).body)).toBe(
    meaning(example("done")),
  );
});

test("a part goes out of its cell to the transfer place for outgoing parts", async () => {
  parts = new Map([["storage-2-3", "B1"]]);

  expect(meaning((await send("Retrieve", example("retrieve"))).body)).toBe(
    meaning(example("retrieve-accepted")),
  );
  expect(moves).toEqual(["B1: storage-2-3 to storage-out"]);
});

test("a refusal is a fault with the reason", async () => {
  parts.set("storage-2-3", "A1");

  const answer = await send("Store", example("store"));

  expect(answer.status).toBe(500);
  expect(meaning(answer.body)).toBe(meaning(example("refusal")));
  expect(moves).toEqual([]);
});

const full = "The cell in row 2 and column 3";
const incoming = "The transfer place for incoming parts";
const outgoing = "The transfer place for outgoing parts";

test.each<[string, string, Record<string, string>, string, string]>([
  [
    "a full cell",
    "Store",
    { "storage-in": "B1", "storage-2-3": "A1" },
    "cell_full",
    `${full} has the part A1.`,
  ],
  ["an empty transfer place", "Store", {}, "transfer_place_empty", `${incoming} is empty.`],
  [
    "a different part in the transfer place",
    "Store",
    { "storage-in": "A1" },
    "different_part",
    `${incoming} has the part A1.`,
  ],
  ["an empty cell", "Retrieve", {}, "cell_empty", `${full} is empty.`],
  [
    "a different part in the cell",
    "Retrieve",
    { "storage-2-3": "A1" },
    "different_part",
    `${full} has the part A1.`,
  ],
  [
    "a full transfer place",
    "Retrieve",
    { "storage-2-3": "B1", "storage-out": "A1" },
    "transfer_place_full",
    `${outgoing} has the part A1.`,
  ],
])("the robot refuses %s", async (_, operation, content, reason, message) => {
  parts = new Map(Object.entries(content));

  expect(await refusal(operation, example(operation.toLowerCase()))).toEqual([reason, message]);
  expect(moves).toEqual([]);
  // The number of the refused order stays free.
  expect((await refusal("GetOrder", example("get-order")))[0]).toBe("unknown_order");
});

test.each(["Store", "Retrieve"])("%s refuses an unknown cell", async (operation) => {
  const body = example(operation.toLowerCase()).replace("<row>2<", "<row>9<");

  expect(await refusal(operation, body)).toEqual([
    "unknown_cell",
    "The rack has no cell in row 9 and column 3.",
  ]);
});

test("the robot says when it cannot look for the part", async () => {
  away = { kind: "unavailable", message: "The world program did not answer." };

  expect(await refusal("Store", example("store"))).toEqual([
    "unavailable",
    "The world program did not answer.",
  ]);
});

test("the same order number does not start a second move", async () => {
  const [first, second] = await Promise.all([
    send("Store", example("store")),
    send("Store", example("store")),
  ]);
  await moveClockTo(25);
  const third = await send("Store", example("store"));

  expect([first.status, second.status, third.status]).toEqual([200, 200, 200]);
  expect(third.body).toContain("<storage:state>done</storage:state>");
  expect(moves).toHaveLength(1);
});

test("the robot refuses a second order while it is busy", async () => {
  await send("Store", example("store"));

  const second = example("store").replace("<order>7<", "<order>8<");

  expect(await refusal("Store", second)).toEqual([
    "busy",
    "The storage robot is busy with the order 7.",
  ]);
});

test.each([
  ["<order>7</order>", "<order>0</order>"],
  ["<order>7</order>", "<order>2147483648</order>"],
  ["<order>7</order>", "<order>seven</order>"],
  ["<order>7</order>", ""],
  ["<part>B1</part>", "<part></part>"],
  ["<row>2</row>", "<row>1.5</row>"],
  ["<column>3</column>", "<column>3</column><speed>2</speed>"],
])("a request with a mistake is not valid: %s to %s", async (text, mistake) => {
  const [reason] = await refusal("Store", example("store").replace(text, mistake));

  expect(reason).toBe("not_valid");
  expect(moves).toEqual([]);
});

test("text with special characters stays the same", async () => {
  parts = new Map([["storage-in", "<A&1>"]]);

  expect(await refusal("Store", example("store"))).toEqual([
    "different_part",
    `${incoming} has the part &lt;A&amp;1&gt;.`,
  ]);
});

const envelope = "http://schemas.xmlsoap.org/soap/envelope/";

test.each([
  "no XML",
  "<a><b></a>",
  "",
  "<a/>",
  `<s:Envelope xmlns:s="${envelope}"/>`,
  `<s:Envelope xmlns:s="${envelope}"><s:Body/></s:Envelope>`,
  `<s:Envelope xmlns:s="${envelope}"><s:Body><Paint/></s:Body></s:Envelope>`,
  example("store").replace("</Store>", "</Store><GetOrder><order>7</order></GetOrder>"),
])("the body %j is not valid, and the robot still operates", async (body) => {
  for (const operation of ["Store", "Paint"]) {
    const answer = await send(operation, body);

    expect(answer.status).toBe(500);
    expect(meaning(answer.body)).toBe(
      meaning(example("refusal"))
        .replace(/<faultstring>[^<]*</, "<faultstring>The request is not a SOAP 1.1 message.<")
        .replace("cell_full", "not_valid"),
    );
  }

  expect((await send("Store", example("store"))).status).toBe(200);
});

test("the type of the content has no effect", async () => {
  const headers = { "content-type": "no type" };

  const wrong = await fetch(address, { method: "POST", headers, body: "no XML" });
  expect(await wrong.text()).toContain("<reason>not_valid</reason>");
  const plain = { "content-type": "application/json" };
  const good = await fetch(address, { method: "POST", headers: plain, body: example("store") });
  expect(good.status).toBe(200);
});

test("the robot reads a message with more details about its form", async () => {
  await send("Store", example("store"));
  const question = example("get-order")
    .replace("<GetOrder", `<GetOrder xmlns:i="${instance}" i:schemaLocation="urn:a a.xsd"`)
    .replace("<order>7<", '<order i:type="OrderNumber">+7<');

  const answer = await send("GetOrder", question);

  expect(question).toContain("i:type");
  expect(meaning(answer.body)).toBe(meaning(example("running")));
});

test("the reason of a mistake in a request is a sentence for people", async () => {
  const mistake = example("store").replace("<row>2<", "<row>0<").replace("<part>B1</part>", "");

  expect(await refusal("Store", mistake)).toEqual([
    "not_valid",
    "The request is not valid. The part is necessary. The row is not a whole number from 1 to 2147483647.",
  ]);
});

test.each([
  ["<part>B1</part>", "<part></part>", "The part is necessary."],
  [
    "<order>7</order>",
    "<order>7</order><order>8</order>",
    "The order is there more than one time.",
  ],
  ["<part>", "<speed>2</speed><part>", "The field speed is unknown."],
])("the robot says what the mistake is: %s to %s", async (text, mistake, message) => {
  expect(await refusal("Store", example("store").replace(text, mistake))).toEqual([
    "not_valid",
    `The request is not valid. ${message}`,
  ]);
});

test("a mistake in the program gives a fault without its details", async () => {
  breaks = true;

  const answer = await send("Store", example("store"));

  expect(answer.status).toBe(500);
  // The client did nothing wrong.
  expect(answer.body).toContain("<faultcode>soap:Server</faultcode>");
  expect(answer.body).toContain("<faultstring>The storage robot has an error.</faultstring>");
  expect(answer.body).not.toContain("A mistake.");
});

test("the active move ends, and the scheduler gets its last state, before the program stops", async () => {
  await send("Store", example("store"));

  const never = (): Promise<never> => new Promise(() => undefined);
  const stopping = storage.stop({ order: never, lastState: never });
  expect(await refusal("Store", example("store").replace("<order>", "<order>1"))).toEqual([
    "unavailable",
    "The program of the storage robot stops.",
  ]);
  clock.advanceTo(25);

  // The program answers this question before it stops.
  expect(meaning((await send("GetOrder", example("get-order"))).body)).toBe(
    meaning(example("done")),
  );
  await stopping;
});

test("a different address does not exist", async () => {
  expect((await fetch(address.replace("/storage", "/other"))).status).toBe(404);
  // Without the question ?wsdl, there is nothing to read.
  expect((await fetch(address)).status).toBe(404);
});

test("an address that is not valid does not stop the program", async () => {
  const { port } = server.server.address() as AddressInfo;
  const socket = connect(port, "127.0.0.1");

  const answer = await new Promise<string>((resolve, reject) => {
    socket.once("data", (data) => {
      resolve(data.toString());
    });
    socket.once("error", reject);
    // fetch() does not send such an address.
    socket.write("GET // HTTP/1.1\r\nHost: robot\r\n\r\n");
  });
  socket.destroy();

  expect(answer).toMatch(/^HTTP\/1\.1 40\d /);
  expect((await send("Store", example("store"))).status).toBe(200);
});

test("the robot does not read a very large request", async () => {
  const space = " ".repeat(100_000);

  expect(await refusal("Store", example("store").replace("<order>", `${space}<order>`))).toEqual([
    "not_valid",
    "The request is larger than 64 kB.",
  ]);
  expect(moves).toEqual([]);
});

test("the robot gives its definition to a client", async () => {
  const response = await fetch(`${address}?wsdl`);

  expect(await response.text()).toContain('targetNamespace="urn:estafet:storage:1"');
});
