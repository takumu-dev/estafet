import type { CSSProperties, ReactElement } from "react";
import {
  describeProblem,
  describeProblemState,
  describeStep,
  formatDuration,
  formatTime,
  stepStateText,
} from "../text.js";
import type { Bar, PlanMark, ProblemMark, Timeline, TimelineStep } from "../timeline.js";
import { Legend } from "./legend.js";
import { PlanBadge } from "./plan-list.js";
import { ProblemBadge } from "./problem-badge.js";

/** In pixels, with the space between two levels. */
const markHeight = 24;

/** The plan beside the actual run, with one row for each device and each vehicle. */
export function TimelineChart({
  timeline,
  time,
}: {
  timeline: Timeline;
  /** The clock of the run. */
  time: number;
}): ReactElement {
  const levels = Math.max(0, ...timeline.marks.map(({ level }) => level + 1));
  const hasProblems = timeline.rows.some(({ problems }) => problems.length > 0);
  return (
    <figure className="timeline">
      <Legend
        names={["planned", "actual", "failed", "mark", ...(hasProblems ? ["delay" as const] : [])]}
      />
      <div className="rows">
        <div className="row marks">
          <div className="row-name">Plans</div>
          <div className="track" style={{ height: `${String(levels * markHeight)}px` }}>
            {timeline.marks.map((mark) => (
              <Mark key={`${String(mark.time)} ${String(mark.plan)}`} mark={mark} />
            ))}
          </div>
        </div>
        {timeline.rows.map((row) => (
          <div className="row" key={row.name}>
            <div className="row-name">{row.name}</div>
            <div className="track">
              {timeline.ticks.map((tick) => (
                <span className="grid-line" key={tick.time} style={{ left: percent(tick.left) }} />
              ))}
              {timeline.marks.map((mark) => (
                <span
                  className="mark-line"
                  key={`${String(mark.time)} ${String(mark.plan)}`}
                  style={{ left: percent(mark.left) }}
                />
              ))}
              {row.steps.map((step) => (
                <StepBars key={step.step.planned.number} step={step} time={time} />
              ))}
              {row.problems.map((mark) => (
                <ProblemSign key={mark.problem.number} mark={mark} />
              ))}
              {timeline.now !== undefined && (
                <span className="now" style={{ left: percent(timeline.now) }} />
              )}
            </div>
          </div>
        ))}
        <div className="row axis" aria-hidden="true">
          <div className="row-name" />
          <div className="track">
            {timeline.ticks.map((tick) => (
              <span className="tick" key={tick.time} style={{ left: percent(tick.left) }}>
                {formatTime(tick.time)}
              </span>
            ))}
          </div>
        </div>
      </div>
    </figure>
  );
}

function Mark({ mark }: { mark: PlanMark }): ReactElement {
  const what = mark.plan === undefined ? "No new plan" : `Plan ${String(mark.plan)}`;
  return (
    <div
      className="mark"
      tabIndex={0}
      role="img"
      aria-label={`${what} at ${formatTime(mark.time)}: ${mark.reason}`}
      style={{ left: percent(mark.left), top: `${String(mark.level * markHeight)}px` }}
    >
      <PlanBadge plan={mark.plan} />
      <span
        className={`tooltip tooltip-below${mark.left > 50 ? " tooltip-left" : ""}`}
        aria-hidden="true"
      >
        <strong>
          {what} at {formatTime(mark.time)}
        </strong>
        <span>{mark.reason}</span>
      </span>
    </div>
  );
}

function ProblemSign({ mark: { problem, left, delay } }: { mark: ProblemMark }): ReactElement {
  const what = describeProblem(problem);
  const when = describeProblemState(problem);
  return (
    <>
      {delay && (
        <span
          className="delay bar-delay"
          style={{ left: percent(delay.left), width: percent(delay.width) }}
        />
      )}
      <div
        className="mark mark-problem"
        tabIndex={0}
        role="img"
        aria-label={`Problem at ${formatTime(problem.reportedAt)}: ${what} ${when}`}
        style={{ left: percent(left) }}
      >
        <ProblemBadge />
        <span
          className={`tooltip tooltip-below${left > 50 ? " tooltip-left" : ""}`}
          aria-hidden="true"
        >
          <strong>Problem at {formatTime(problem.reportedAt)}</strong>
          <span>{what}</span>
          <span>{when}</span>
        </span>
      </div>
    </>
  );
}

function StepBars({ step, time }: { step: TimelineStep; time: number }): ReactElement {
  const { planned, state, startedAt, endedAt } = step.step;
  const isLate = step.box.left > 50;
  const failed = state === "FAILED" ? " bar-failed" : "";
  return (
    <div
      className="step"
      tabIndex={0}
      role="img"
      aria-label={`${planned.part}: ${describeStep(step.step)}, ${stepStateText[state]}`}
      style={{
        left: percent(step.box.left),
        width: percent(step.box.width),
      }}
    >
      <span className="bar bar-planned" style={inside(step.planned, step.box)} />
      {step.actual && (
        <span className={`bar bar-actual${failed}`} style={inside(step.actual, step.box)}>
          <span className="bar-text">{planned.part}</span>
        </span>
      )}
      <span className={`tooltip${isLate ? " tooltip-left" : ""}`} aria-hidden="true">
        <strong>{describeStep(step.step)}</strong>
        <span>
          Plan: {formatTime(planned.start)} to {formatTime(planned.end)} (
          {formatDuration(planned.start, planned.end)})
        </span>
        {startedAt !== null && (
          <span>
            Actual: {formatTime(startedAt)} to {endedAt === null ? "now" : formatTime(endedAt)} (
            {formatDuration(startedAt, endedAt ?? time)})
          </span>
        )}
      </span>
    </div>
  );
}

function percent(value: number): string {
  return `${String(value)}%`;
}

/** The position of a bar in the box around it. A step without a duration fills its thin box. */
function inside(bar: Bar, box: Bar): CSSProperties {
  if (box.width === 0) {
    return { left: 0, width: "100%" };
  }
  return {
    left: percent(((bar.left - box.left) / box.width) * 100),
    width: percent((bar.width / box.width) * 100),
  };
}
