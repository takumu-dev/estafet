/** The time of the run in seconds. Somebody else moves the clock with `advanceTo`. */
export class RunClock {
  #now = 0;
  #waiting: { readonly time: number; readonly wake: () => void }[] = [];

  get now(): number {
    return this.#now;
  }

  /** Moves the clock, and wakes everybody who waits for this time. It never goes back. */
  advanceTo(time: number): void {
    this.#now = Math.max(this.#now, time);
    const ready = this.#waiting.filter((waiter) => waiter.time <= this.#now);
    this.#waiting = this.#waiting.filter((waiter) => waiter.time > this.#now);
    for (const waiter of ready) {
      waiter.wake();
    }
  }

  /** Waits until the clock shows this time or a later one. */
  async waitUntil(time: number): Promise<void> {
    if (time <= this.#now) {
      return;
    }
    await new Promise<void>((wake) => {
      this.#waiting.push({ time, wake });
    });
  }
}
