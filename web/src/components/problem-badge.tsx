import type { ReactElement } from "react";

/** The sign of a problem. The timeline has the same sign. */
export function ProblemBadge(): ReactElement {
  return (
    <span className="badge badge-problem" aria-hidden="true">
      !
    </span>
  );
}
