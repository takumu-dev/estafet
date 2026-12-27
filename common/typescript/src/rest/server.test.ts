import { expect, test } from "vitest";

import { createRestServer, orderInPath } from "./index.js";

test("an error of the program is not a mistake of the scheduler", async () => {
  const server = createRestServer("machine");
  server.get("/broken", () => {
    throw new Error("A mistake in the code.");
  });

  const response = await server.inject("/broken");

  expect([response.statusCode, response.json()]).toEqual([
    503,
    { reason: "unavailable", message: "The machine has an error." },
  ]);
});

test("a body that is not JSON is not valid", async () => {
  const server = createRestServer("machine");
  server.post("/orders", () => "done");

  const response = await server.inject({
    method: "POST",
    url: "/orders",
    headers: { "content-type": "application/json" },
    payload: "{",
  });

  expect([response.statusCode, response.json()]).toEqual([
    400,
    { reason: "not_valid", message: "The body is not JSON." },
  ]);
});

test("an order number in a path is a whole number from 1", () => {
  expect(orderInPath.parse("7")).toBe(7);
  for (const text of ["0", "1.5", "seven", "2147483648"]) {
    expect(orderInPath.safeParse(text).success).toBe(false);
  }
});
