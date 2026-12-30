import type { ReactElement } from "react";
import type { Part } from "../run.js";
import { partStateText } from "../text.js";
import { StateMark } from "./state-mark.js";

/** The state and the place of each part. */
export function PartList({ parts }: { parts: readonly Part[] }): ReactElement {
  return (
    <dl>
      {parts.map((part) => (
        <div key={part.name}>
          <dt>
            {part.name} <span className="quiet">type {part.type}</span>
            {part.rejection && <div className="quiet">{part.rejection.reason}</div>}
          </dt>
          <dd>
            <StateMark state={part.state} text={partStateText[part.state]} />
            <span className="part-place">{part.place}</span>
          </dd>
        </div>
      ))}
    </dl>
  );
}
