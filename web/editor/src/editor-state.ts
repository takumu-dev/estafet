import type { Factory } from "./factory.js";
import { record, redo, startHistory, undo, type History } from "./history.js";

/** The factory that the user edits, with all its changes. */
export interface EditorState {
  readonly history: History<Factory>;
  /** The factory in the file. */
  readonly saved: Factory;
  /** The path of the object that the user selected. */
  readonly selected: string | undefined;
  /** The field of the last change. Each next change of the same field is a part of that change. */
  readonly field: string | undefined;
}

export type EditorAction =
  | {
      readonly kind: "change";
      readonly factory: Factory;
      /** A field that changes many times in sequence, such as a number while the user writes it. */
      readonly field?: string | undefined;
      /** The new object, which the user then has in view. */
      readonly select?: string | undefined;
    }
  | { readonly kind: "select"; readonly path: string | undefined }
  | { readonly kind: "undo" }
  | { readonly kind: "redo" }
  | { readonly kind: "saved"; readonly factory: Factory };

export function startEditing(factory: Factory): EditorState {
  return {
    history: startHistory(factory),
    saved: factory,
    selected: undefined,
    field: undefined,
  };
}

export function reduce(state: EditorState, action: EditorAction): EditorState {
  switch (action.kind) {
    case "change": {
      const { history, field } = changeHistory(state, action.factory, action.field);
      return { ...state, history, field, selected: action.select ?? state.selected };
    }
    case "select":
      return { ...state, selected: action.path, field: undefined };
    case "undo":
      return { ...state, history: undo(state.history), field: undefined };
    case "redo":
      return { ...state, history: redo(state.history), field: undefined };
    case "saved":
      return { ...state, saved: action.factory, field: undefined };
  }
}

function changeHistory(
  { history, field: lastField }: EditorState,
  factory: Factory,
  field: string | undefined,
): Pick<EditorState, "history" | "field"> {
  const last = history.past.at(-1);
  if (field === undefined || field !== lastField || !last) {
    return isSame(factory, history.present)
      ? { history, field: undefined }
      : { history: record(history, factory), field };
  }
  // The user wrote the old value again, or a wrong one, so there is no change that they can undo.
  return isSame(factory, last)
    ? { history: { ...undo(history), future: [] }, field: undefined }
    : { history: { ...history, present: factory }, field };
}

function isSame(one: Factory, other: Factory): boolean {
  return one === other || JSON.stringify(one) === JSON.stringify(other);
}

export function hasChanges(state: EditorState): boolean {
  return !isSame(state.history.present, state.saved);
}
