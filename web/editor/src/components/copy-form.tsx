import { useState, type ReactElement } from "react";
import { isName, nameRule } from "./fields.js";

/** Asks for the name of a new factory, and saves a copy with this name. */
export function CopyForm({
  onCopy,
  onCancel,
}: {
  onCopy: (name: string) => void;
  onCancel: () => void;
}): ReactElement {
  const [name, setName] = useState("");
  return (
    <form
      className="copy-form"
      onSubmit={(event) => {
        event.preventDefault();
        if (isName(name)) {
          onCopy(name);
        }
      }}
    >
      <label htmlFor="copy-name">Name of the copy</label>
      <input
        id="copy-name"
        value={name}
        maxLength={40}
        spellCheck={false}
        autoComplete="off"
        autoFocus
        aria-describedby="copy-name-rule"
        onChange={(event) => {
          setName(event.currentTarget.value);
        }}
      />
      <button type="submit" className="button-main" disabled={!isName(name)}>
        Save the copy
      </button>
      <button type="button" onClick={onCancel}>
        Cancel
      </button>
      <p className="quiet" id="copy-name-rule">
        {nameRule}
      </p>
    </form>
  );
}
