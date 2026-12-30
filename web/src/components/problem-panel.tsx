import { useState, type ReactElement } from "react";
import type { NewProblem } from "../problem-source.js";
import type { ProblemList } from "../problems.js";
import type { Run } from "../run.js";
import {
  describePossibleProblem,
  describeProblem,
  describeProblemState,
  formatTime,
} from "../text.js";
import { ProblemBadge } from "./problem-badge.js";

/** One button for each machine and each vehicle, and all problems of the run. */
export function ProblemPanel({
  run,
  isConnected,
  list,
  makeProblem,
}: {
  run: Run;
  isConnected: boolean;
  list: ProblemList;
  makeProblem: (device: string) => Promise<NewProblem>;
}): ReactElement {
  const [message, setMessage] = useState("");
  const [isBusy, setIsBusy] = useState(false);
  const late = new Set(
    list.problems.filter(({ state }) => state !== "ended").map(({ device }) => device),
  );

  async function make(device: string): Promise<void> {
    setIsBusy(true);
    setMessage(describeNewProblem(await makeProblem(device)));
    setIsBusy(false);
  }

  return (
    <>
      <p className="quiet">
        The scheduler gets no message about a problem. It sees only that a step is late.
      </p>
      <div className="buttons" role="group" aria-label="Make a problem">
        {list.possible.map((problem) => (
          <button
            type="button"
            key={problem.device}
            disabled={!isConnected || run.state !== "RUNNING" || late.has(problem.device) || isBusy}
            onClick={() => void make(problem.device)}
          >
            {problem.device} <span className="quiet">{describePossibleProblem(problem)}</span>
          </button>
        ))}
      </div>
      <p className="quiet" role="status">
        {message}
      </p>
      <ol className="plans">
        {list.problems.toReversed().map((problem) => (
          <li key={problem.number}>
            <ProblemBadge />
            <span>
              {describeProblem(problem)}{" "}
              <span className="quiet">{describeProblemState(problem)}</span>
            </span>
            <span className="number quiet">{formatTime(problem.reportedAt)}</span>
          </li>
        ))}
      </ol>
    </>
  );
}

function describeNewProblem(result: NewProblem): string {
  switch (result.kind) {
    case "made":
      return describeProblem(result.problem);
    case "refused":
      return result.reason;
    case "failed":
      return "The world program gave no correct answer. Look at the list of the problems, then try again.";
  }
}
