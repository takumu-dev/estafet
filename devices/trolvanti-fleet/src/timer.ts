/** Stops something that a timer does later. */
export type StopTimer = () => void;

/** Does something later, in milliseconds of real time. */
export interface Timer {
  after(time: number, act: () => void): StopTimer;
  every(time: number, act: () => void): StopTimer;
}

export const realTimer: Timer = {
  after: (time, act) => {
    const timeout = setTimeout(act, time);
    return () => {
      clearTimeout(timeout);
    };
  },
  every: (time, act) => {
    const interval = setInterval(act, time);
    return () => {
      clearInterval(interval);
    };
  },
};
