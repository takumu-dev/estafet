import type { CSSProperties, ReactElement } from "react";
import type { Run } from "../run.js";
import { describeStep, formatDuration, formatTime, stepStateText } from "../text.js";
import { makeTimeline, type Bar, type TimelineStep } from "../timeline.js";

/** The plan beside the actual run, with one row for each device and each vehicle. */
export function TimelineChart({ run }: { run: Run }): ReactElement {
  const timeline = makeTimeline(run);
  return (
    <figure className="timeline">
      <ul className="legend" aria-label="Legend">
        <li>
          <span className="swatch bar-planned" /> Plan
        </li>
        <li>
          <span className="swatch bar-actual" /> Actual
        </li>
        <li>
          <span className="swatch bar-failed" /> Failed
        </li>
      </ul>
      <div className="rows">
        {timeline.rows.map((row) => (
          <div className="row" key={row.name}>
            <div className="row-name">{row.name}</div>
            <div className="track">
              {timeline.ticks.map((tick) => (
                <span className="grid-line" key={tick.time} style={{ left: percent(tick.left) }} />
              ))}
              {row.steps.map((step) => (
                <StepBars key={step.step.planned.number} step={step} time={run.time} />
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
