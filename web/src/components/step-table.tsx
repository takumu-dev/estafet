import type { ReactElement } from "react";
import type { Step } from "../run.js";
import { describeStep, formatDuration, formatTime, stepStateText } from "../text.js";
import { StateMark } from "./state-mark.js";

/** All steps of the active plan, with the planned and the actual times. */
export function StepTable({ steps }: { steps: readonly Step[] }): ReactElement {
  return (
    <div className="table-frame">
      <table>
        <thead>
          <tr>
            <th scope="col">Step</th>
            <th scope="col">Part</th>
            <th scope="col">Device</th>
            <th scope="col">Task</th>
            <th scope="col">State</th>
            <th scope="col" className="number">
              Plan
            </th>
            <th scope="col" className="number">
              Start
            </th>
            <th scope="col" className="number">
              End
            </th>
            <th scope="col" className="number">
              Duration
            </th>
          </tr>
        </thead>
        <tbody>
          {steps.map((step) => (
            <tr key={step.planned.number}>
              <td>{step.planned.number}</td>
              <td>{step.planned.part}</td>
              <td>{step.planned.device}</td>
              <td>
                {describeStep(step)}
                {step.failure !== null && <div className="failure">{step.failure}</div>}
              </td>
              <td>
                <StateMark state={step.state} text={stepStateText[step.state]} />
              </td>
              <td className="number">
                {formatTime(step.planned.start)} to {formatTime(step.planned.end)}
              </td>
              <td className="number">{step.startedAt !== null && formatTime(step.startedAt)}</td>
              <td className="number">
                {step.endedAt !== null && formatTime(step.endedAt)}
                {step.endedAt === null && step.expectedEnd !== null && (
                  <span className="quiet">expected {formatTime(step.expectedEnd)}</span>
                )}
              </td>
              <td className="number">
                {step.startedAt !== null &&
                  step.endedAt !== null &&
                  formatDuration(step.startedAt, step.endedAt)}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
