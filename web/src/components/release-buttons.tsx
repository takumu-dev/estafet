import { useState, type ReactElement } from "react";
import type { Run } from "../run.js";
import type { Release, RunControls } from "../run-source.js";

/** One button for each part type. It brings the next spare part of the type into the run. */
export function ReleaseButtons({
  run,
  isConnected,
  controls,
}: {
  run: Run;
  isConnected: boolean;
  controls: RunControls;
}): ReactElement {
  const [message, setMessage] = useState("");
  // Two fast clicks must not release two parts.
  const [isBusy, setIsBusy] = useState(false);
  const types = [...new Set(run.parts.map(({ type }) => type))].toSorted();

  async function release(type: string): Promise<void> {
    setIsBusy(true);
    setMessage(describeRelease(await controls.releasePart(type)));
    setIsBusy(false);
  }

  return (
    <div className="release">
      <div className="buttons" role="group" aria-label="Release a spare part">
        {types.map((type) => {
          const left = run.parts.filter(
            (part) => part.type === type && part.state === "SPARE",
          ).length;
          return (
            <button
              type="button"
              key={type}
              disabled={!isConnected || run.state !== "RUNNING" || left === 0 || isBusy}
              onClick={() => void release(type)}
            >
              Add part {type} <span className="quiet">{left} left</span>
            </button>
          );
        })}
      </div>
      <p className="quiet" role="status">
        {message}
      </p>
    </div>
  );
}

function describeRelease(release: Release): string {
  switch (release.kind) {
    case "released":
      return `The part ${release.part} comes into the run.`;
    case "refused":
      return release.reason;
    case "failed":
      return "The scheduler gave no correct answer. Look at the list of the parts, then try again.";
  }
}
