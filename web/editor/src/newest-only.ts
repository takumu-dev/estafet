/**
 * Does a slow work for each new input, but only one at a time. Only the newest input waits, so the
 * page does not wait for the results of inputs that are old.
 */
export function newestOnly<Input>(work: (input: Input) => Promise<void>): (input: Input) => void {
  let next: { readonly input: Input } | undefined;
  let isBusy = false;

  async function workOnAll(): Promise<void> {
    isBusy = true;
    while (next) {
      const { input } = next;
      next = undefined;
      await work(input);
    }
    isBusy = false;
  }

  return (input) => {
    next = { input };
    if (!isBusy) {
      void workOnAll();
    }
  };
}
