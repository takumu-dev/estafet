/** All states of a document, so that the user can undo a change and do it again. */
export interface History<State> {
  readonly past: readonly State[];
  readonly present: State;
  readonly future: readonly State[];
}

/** More changes than a person wants to undo. */
const maximumLength = 200;

export function startHistory<State>(present: State): History<State> {
  return { past: [], present, future: [] };
}

export function record<State>(history: History<State>, next: State): History<State> {
  if (next === history.present) {
    return history;
  }
  return {
    past: [...history.past, history.present].slice(-maximumLength),
    present: next,
    future: [],
  };
}

export function undo<State>(history: History<State>): History<State> {
  const last = history.past.at(-1);
  return last === undefined
    ? history
    : {
        past: history.past.slice(0, -1),
        present: last,
        future: [history.present, ...history.future],
      };
}

export function redo<State>(history: History<State>): History<State> {
  const [next, ...future] = history.future;
  return next === undefined
    ? history
    : { past: [...history.past, history.present], present: next, future };
}
