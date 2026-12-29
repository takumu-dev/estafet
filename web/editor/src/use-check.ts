import { useEffect, useState } from "react";
import { connectCheck, notChecked, type CheckedFactory } from "./checked-factory.js";
import type { EditorSource } from "./editor-source.js";
import type { Factory } from "./factory.js";
import { newestOnly } from "./newest-only.js";

export interface CheckState {
  readonly checked: CheckedFactory;
  /** The factory that the last check read. */
  readonly factory: Factory | undefined;
  /** Why the last check was not possible. */
  readonly failure: string | undefined;
}

/** After this time, the page tries a check again that was not possible. */
const retryMs = 2000;

/** Checks the factory after each change. */
export function useCheck(source: EditorSource, factory: Factory): CheckState {
  const [state, setState] = useState<CheckState>({
    checked: notChecked,
    factory: undefined,
    failure: undefined,
  });
  const [check] = useState(() =>
    newestOnly(async (next: Factory) => {
      try {
        const result = await source.checkFactory(next);
        setState((last) => ({
          checked: connectCheck(next, result, last.checked),
          factory: next,
          failure: undefined,
        }));
      } catch (error) {
        setState((last) => ({ ...last, failure: messageOf(error) }));
      }
    }),
  );
  useEffect(() => {
    check(factory);
  }, [check, factory]);
  const { failure } = state;
  useEffect(() => {
    if (failure === undefined) {
      return undefined;
    }
    const timer = setInterval(() => {
      check(factory);
    }, retryMs);
    return () => {
      clearInterval(timer);
    };
  }, [check, factory, failure]);
  return state;
}

export function messageOf(error: unknown): string {
  return error instanceof Error ? error.message : String(error);
}
