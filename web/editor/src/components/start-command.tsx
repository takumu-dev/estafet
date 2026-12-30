import { useState, type ReactElement } from "react";
import type { CheckedFactory } from "../checked-factory.js";
import { SelectField } from "./fields.js";

/** The scenario with the most functions of the factory. */
const favorite = "full-run";

/** The command that starts the factory after the save. */
export function StartCommand({
  name,
  scenarios,
}: {
  name: string;
  scenarios: CheckedFactory["scenarios"];
}): ReactElement {
  const possible = scenarios
    .filter((scenario) => scenario.problems.length === 0)
    .map((scenario) => scenario.name);
  const [selected, setSelected] = useState(favorite);
  const [copy, setCopy] = useState<"done" | "refused">();
  const scenario = possible.includes(selected) ? selected : possible[0];
  if (scenario === undefined) {
    return (
      <section aria-label="Start command">
        <p role="status">
          The factory {name} is saved, but it can do no scenario. The list of the scenarios shows
          the reasons.
        </p>
      </section>
    );
  }
  const command = `./start.sh ${scenario} --factory ${name}`;
  return (
    <section aria-label="Start command">
      <p role="status">The factory {name} is saved. This command starts it:</p>
      <div className="command">
        <code>{command}</code>
        <button
          type="button"
          onClick={() => {
            navigator.clipboard.writeText(command).then(
              () => {
                setCopy("done");
              },
              () => {
                setCopy("refused");
              },
            );
          }}
        >
          {copy === "done" ? "Copied" : "Copy"}
        </button>
        {copy === "refused" && <p role="status">Select the command, and copy it.</p>}
      </div>
      <SelectField
        label="Scenario"
        value={scenario}
        options={possible.map((one) => ({ value: one, text: one }))}
        onChange={(value) => {
          setSelected(value);
          setCopy(undefined);
        }}
      />
      <p className="quiet">A factory that runs now does not change.</p>
    </section>
  );
}
