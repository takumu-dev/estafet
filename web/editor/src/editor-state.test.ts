import { describe, expect, it } from "vitest";
import { hasChanges, reduce, startEditing, type EditorAction } from "./editor-state.js";
import { exampleFactory } from "./example-factory.js";
import type { Factory } from "./factory.js";

const named = (name: string): Factory => ({ ...exampleFactory, name });
const [a, b, c] = [named("a"), named("b"), named("c")];

function play(...actions: EditorAction[]): ReturnType<typeof reduce> {
  return actions.reduce(reduce, startEditing(a));
}

describe("the state of the editor", () => {
  it("goes back and forward through the changes", () => {
    const change = (factory: Factory): EditorAction => ({ kind: "change", factory });
    const present = (...actions: EditorAction[]): Factory =>
      play(change(b), change(c), ...actions).history.present;

    expect(present({ kind: "undo" })).toBe(b);
    expect(present({ kind: "undo" }, { kind: "undo" }, { kind: "undo" })).toBe(a);
    expect(present({ kind: "undo" }, { kind: "redo" }, { kind: "redo" })).toBe(c);
    expect(present({ kind: "undo" }, change(a), { kind: "redo" })).toBe(a);
    // The second one changed nothing.
    expect(present(change(c), { kind: "undo" })).toBe(b);
  });

  it("is one change while the user writes in one field", () => {
    const write = (factory: Factory): EditorAction => ({ kind: "change", factory, field: "x" });

    expect(play(write(b), write(c), { kind: "undo" }).history.present).toBe(a);
    // The user selected something between the two changes.
    const twice = play(write(b), { kind: "select", path: "$" }, write(c), { kind: "undo" });
    expect(twice.history.present).toBe(b);
    const again = play(write(b), { kind: "undo" }, write(c), { kind: "undo" });
    expect(again.history.present).toBe(a);
  });

  it("knows if there are changes that are not saved", () => {
    const change: EditorAction = { kind: "change", factory: b };
    expect(hasChanges(play())).toBe(false);
    expect(hasChanges(play(change))).toBe(true);
    expect(hasChanges(play(change, { kind: "undo" }))).toBe(false);
    expect(hasChanges(play(change, { kind: "saved", factory: b }))).toBe(false);
    // The user made a change while the editor saved the last one.
    expect(hasChanges(play(change, { kind: "saved", factory: a }))).toBe(true);
  });
});
