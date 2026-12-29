import type { ReactElement } from "react";
import type { CheckedFactory } from "../checked-factory.js";
import type { FactoryError } from "../editor-source.js";
import { countText } from "../text.js";

/** All errors of the factory. A click on an error selects its object. */
export function ErrorList({
  errors,
  onSelect,
}: {
  errors: readonly FactoryError[];
  onSelect: (error: FactoryError) => void;
}): ReactElement {
  return (
    <section aria-labelledby="errors-title">
      <h2 id="errors-title">
        {errors.length === 0 ? "No errors" : countText(errors.length, "error", "errors")}
      </h2>
      {errors.length === 0 ? (
        <p className="quiet">The start command can use this factory.</p>
      ) : (
        <ul className="results">
          {errors.map((error) => (
            <li key={`${error.text} ${error.paths.join(" ")}`}>
              <button
                type="button"
                className="result has-error"
                disabled={error.paths.length === 0}
                onClick={() => {
                  onSelect(error);
                }}
              >
                <span className="result-icon" aria-hidden="true">
                  !
                </span>
                {error.text}
              </button>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

/** What can be a problem in some runs. The user can save the factory with a hint. */
export function HintList({ hints }: { hints: readonly string[] }): ReactElement | null {
  if (hints.length === 0) {
    return null;
  }
  return (
    <section aria-labelledby="hints-title">
      <h2 id="hints-title">Hints</h2>
      {hints.map((hint) => (
        <p key={hint}>{hint}</p>
      ))}
    </section>
  );
}

/** Which scenarios the factory can do. A factory does not need to be able to do all of them. */
export function ScenarioList({
  scenarios,
}: {
  scenarios: CheckedFactory["scenarios"];
}): ReactElement | null {
  if (scenarios.length === 0) {
    return null;
  }
  const possible = scenarios.filter((scenario) => scenario.problems.length === 0);
  const others = scenarios.filter((scenario) => scenario.problems.length > 0);
  return (
    <section aria-labelledby="scenarios-title">
      <h2 id="scenarios-title">Scenarios</h2>
      <p className="quiet">
        The factory can do {possible.length} of {scenarios.length} scenarios.
      </p>
      {others.map((scenario) => (
        <details key={scenario.name}>
          <summary>{scenario.name} is not possible</summary>
          <ul>
            {scenario.problems.map((problem) => (
              <li key={problem}>{problem}</li>
            ))}
          </ul>
        </details>
      ))}
    </section>
  );
}
