import { expect, test } from "vitest";

import { Mailbox } from "./mailbox.js";

test("the mailbox waits for all messages", async () => {
  const mailbox = new Mailbox();
  let isDone = false;
  const waiting = mailbox
    .waitUntilReceived(
      new Map([
        ["a", 2],
        ["b", 1],
      ]),
    )
    .then((lost) => {
      isDone = true;
      return lost;
    });
  for (const program of ["a", "b"]) {
    mailbox.countReceived(program);
    await new Promise(setImmediate);
    expect(isDone).toBe(false);
  }

  mailbox.countReceived("a");

  expect(await waiting).toEqual([]);
});

test("a lost message stops the program only one time", async () => {
  const mailbox = new Mailbox(10);

  expect(await mailbox.waitUntilReceived(new Map([["a", 3]]))).toEqual(["a"]);
  expect(await mailbox.waitUntilReceived(new Map([["a", 3]]))).toEqual([]);
});

test("the sent messages have a number for each program", () => {
  const mailbox = new Mailbox();
  for (const program of ["a", "b", "a"]) {
    mailbox.countSent(program);
  }

  expect([...mailbox.sent]).toEqual([
    ["a", 2],
    ["b", 1],
  ]);
});
