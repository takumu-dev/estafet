/** The time of the run in seconds. Somebody else moves the clock with `advanceTo`. */
export class RunClock {
  #now = 0;
  #waiting: { readonly time: number; readonly wake: () => void }[] = [];
  #holds = 0;
  #worked = false;
  #idleWaiters: (() => void)[] = [];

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
    if (time > this.#now) {
      await new Promise<void>((wake) => {
        this.#waiting.push({ time, wake });
      });
    }
  }

  /**
   * Says that there is work which must end before the clock moves again. Only a clock that waits for
   * its programs obeys this. The clock of the 3D world goes on.
   */
  hold(): ClockHold {
    let holds = false;
    const take = (): void => {
      holds = true;
      this.#holds += 1;
      this.#worked = true;
    };
    const release = (): void => {
      if (holds) {
        holds = false;
        this.#holds -= 1;
        this.#wakeWhenIdle();
      }
    };
    take();
    return {
      release,
      waitUntil: async (time) => {
        if (time > this.#now) {
          release();
          await new Promise<void>((resolve) => {
            const wake = (): void => {
              // The clock is not idle before the work continues.
              take();
              resolve();
            };
            this.#waiting.push({ time, wake });
          });
        }
      },
    };
  }

  /** Waits until no work holds the clock. */
  async waitUntilIdle(): Promise<void> {
    if (this.#holds > 0) {
      await new Promise<void>((resolve) => {
        this.#idleWaiters.push(resolve);
      });
    }
  }

  /** Tells if there was work since the last call of this function. */
  takeWorked(): boolean {
    const worked = this.#worked;
    this.#worked = false;
    return worked;
  }

  #wakeWhenIdle(): void {
    if (this.#holds === 0) {
      const waiters = this.#idleWaiters;
      this.#idleWaiters = [];
      for (const wake of waiters) {
        wake();
      }
    }
  }
}

/** Work that holds the clock, except while it waits for a later time. */
export interface ClockHold {
  /** Says that the work ended. A second call changes nothing. */
  release(): void;
  /** Waits until the clock shows this time or a later one. The clock can move during this time. */
  waitUntil(time: number): Promise<void>;
}
