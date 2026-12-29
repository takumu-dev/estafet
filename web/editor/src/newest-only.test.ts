import { expect, it } from "vitest";
import { newestOnly } from "./newest-only.js";

it("does one work at a time, and only the newest input waits", async () => {
  const started: number[] = [];
  const ends: (() => void)[] = [];
  const work = newestOnly((input: number) => {
    started.push(input);
    return new Promise<void>((resolve) => {
      ends.push(resolve);
    });
  });
  const endNext = async (): Promise<void> => {
    ends.shift()?.();
    await new Promise((resolve) => {
      setTimeout(resolve);
    });
  };

  work(1);
  work(2);
  work(3);
  expect(started).toEqual([1]);

  await endNext();
  expect(started).toEqual([1, 3]);

  await endNext();
  work(4);
  expect(started).toEqual([1, 3, 4]);
});
