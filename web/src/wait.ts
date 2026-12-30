/** Returns if a signal came. A direct look at the property would stay the same for the type checker. */
export function isAborted(signal: AbortSignal): boolean {
  return signal.aborted;
}

/** Waits for a time of the computer, or until the signal. */
export function wait(milliseconds: number, signal: AbortSignal): Promise<void> {
  return new Promise((resolve) => {
    if (signal.aborted) {
      resolve();
      return;
    }
    const end = (): void => {
      clearTimeout(timer);
      signal.removeEventListener("abort", end);
      resolve();
    };
    const timer = setTimeout(end, milliseconds);
    signal.addEventListener("abort", end);
  });
}
