import type { ReactElement } from "react";

const entries = {
  planned: { swatch: "bar-planned", text: "Plan" },
  actual: { swatch: "bar-actual", text: "Actual" },
  failed: { swatch: "bar-failed", text: "Failed" },
  mark: { swatch: "swatch-mark", text: "New plan" },
  delay: { swatch: "bar-delay", text: "Time of a problem" },
} as const;

/** Tells what the colors and the lines of a chart mean. */
export function Legend({ names }: { names: readonly (keyof typeof entries)[] }): ReactElement {
  return (
    <ul className="legend" aria-label="Legend">
      {names.map((name) => (
        <li key={name}>
          <span className={`swatch ${entries[name].swatch}`} /> {entries[name].text}
        </li>
      ))}
    </ul>
  );
}
