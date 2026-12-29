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
      const isSameField = action.field !== undefined && action.field === state.field;
      const history = isSameField
        ? { ...state.history, present: action.factory }
        : record(state.history, action.factory);
      return { ...state, history, field: action.field, selected: action.select ?? state.selected };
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

export function hasChanges(state: EditorState): boolean {
  return state.history.present !== state.saved;
}
