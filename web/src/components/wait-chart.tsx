import type { CSSProperties, ReactElement } from "react";
import { formatTime, waitResultText } from "../text.js";
import type { Wait, WaitGroup } from "../waits.js";
import { Legend } from "./legend.js";
import { StateMark } from "./state-mark.js";

/** The time of each part between two processes, with the two limits of the scenario. */
export function WaitChart({ group }: { group: WaitGroup }): ReactElement {
  const { limit, waits } = group;
  const longest = Math.max(
    limit.maximum,
    ...waits.map(({ planned, actual }) => Math.max(planned ?? 0, actual ?? 0)),
  );
  // The line of the maximum stays inside of the chart.
  const toPercent = (seconds: number): string => `${String((seconds / (longest * 1.05)) * 100)}%`;
  const limits: [string, number, string][] = [
    ["limit-planned", limit.planned, "planned"],
    ["limit-maximum", limit.maximum, "maximum"],
  ];
  return (
    <figure className="waits">
      <Legend names={["planned", "actual"]} />
      <div className="wait wait-head" aria-hidden="true">
        <span />
        <div className="wait-track">
          {limits.map(([name, seconds, text]) => (
            <span className={`limit-text ${name}`} key={name} style={{ left: toPercent(seconds) }}>
              {text} {formatTime(seconds)}
            </span>
          ))}
        </div>
      </div>
      <ul aria-label={`From ${limit.after} to ${limit.before}`}>
        {waits.map((wait) => (
          <li className="wait" key={wait.number}>
            <span>{wait.part}</span>
            <div className="wait-track" aria-hidden="true">
              {limits.map(([name, seconds]) => (
                <span className={`limit ${name}`} key={name} style={{ left: toPercent(seconds) }} />
              ))}
              {wait.planned !== undefined && (
                <span className="wait-bar bar-planned" style={widthOf(toPercent(wait.planned))} />
              )}
              {wait.actual !== undefined && (
                <span
                  className={`wait-bar wait-${wait.result.toLowerCase()}`}
                  style={widthOf(toPercent(wait.actual))}
                />
              )}
            </div>
            <WaitText wait={wait} />
          </li>
        ))}
      </ul>
    </figure>
  );
}

function WaitText({ wait }: { wait: Wait }): ReactElement {
  return (
    <span className="wait-text">
      <span className="number">{formatTime(wait.actual ?? wait.planned ?? 0)}</span>
      {wait.actual === undefined ? (
        <StateMark state="PLANNED" text="Planned" />
      ) : (
        <StateMark
          state={wait.result}
          text={
            wait.isActive
              ? `Waits now. ${waitResultText[wait.result]}`
              : waitResultText[wait.result]
          }
        />
      )}
    </span>
  );
}

function widthOf(width: string): CSSProperties {
  return { width };
}
