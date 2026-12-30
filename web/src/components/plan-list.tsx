import type { ReactElement } from "react";
import { formatTime } from "../text.js";
import type { PlanMark } from "../timeline.js";

/** Each new plan with its reason, and each time without a new plan. The newest one comes first. */
export function PlanList({ marks }: { marks: readonly PlanMark[] }): ReactElement {
  if (marks.length === 0) {
    return <p className="quiet">There is no plan until all devices are ready.</p>;
  }
  return (
    <ol className="plans">
      {marks.toReversed().map((mark) => (
        <li key={`${String(mark.time)} ${String(mark.plan)}`}>
          <PlanBadge plan={mark.plan} />
          <span>
            {mark.plan === undefined && "No new plan, so the old one continued. "}
            {mark.reason}
          </span>
          <span className="number quiet">{formatTime(mark.time)}</span>
        </li>
      ))}
    </ol>
  );
}

/** The number of a plan. The timeline has the same signs. */
export function PlanBadge({ plan }: { plan: number | undefined }): ReactElement {
  return (
    <span className={`badge${plan === undefined ? " badge-missed" : ""}`}>
      {plan ?? <span aria-hidden="true">–</span>}
    </span>
  );
}
