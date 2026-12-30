import type { StopTimer, Timer } from "./timer.js";

interface Task {
  at: number;
  readonly period: number | undefined;
  readonly act: () => void;
}

/** A timer whose time moves only when a test moves it. */
export class ManualTimer implements Timer {
  readonly #tasks = new Set<Task>();
  #now = 0;

  after(time: number, act: () => void): StopTimer {
    return this.#add({ at: this.#now + time, period: undefined, act });
  }

  every(time: number, act: () => void): StopTimer {
    return this.#add({ at: this.#now + time, period: time, act });
  }

  /** Does everything that must occur in this time, in the correct sequence. */
  advance(time: number): void {
    const end = this.#now + time;
    for (;;) {
      const [next] = [...this.#tasks].sort((one, other) => one.at - other.at);
      if (next === undefined || next.at > end) {
        this.#now = end;
        return;
      }
      this.#now = next.at;
      if (next.period === undefined) {
        this.#tasks.delete(next);
      } else {
        next.at += next.period;
      }
      next.act();
    }
  }

  #add(task: Task): StopTimer {
    this.#tasks.add(task);
    return () => {
      this.#tasks.delete(task);
    };
  }
}
