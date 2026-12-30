import type { ReactElement } from "react";
import type { RunProblems } from "../use-problems.js";
import type { RunControls } from "../run-source.js";
import type { Run, Vehicle } from "../run.js";
import { describeVehicle, deviceStateText, formatTime, runStateText } from "../text.js";
import { makeTimeline } from "../timeline.js";
import { findWaits } from "../waits.js";
import { PartList } from "./part-list.js";
import { PlanList } from "./plan-list.js";
import { ProblemPanel } from "./problem-panel.js";
import { ReleaseButtons } from "./release-buttons.js";
import { StateMark } from "./state-mark.js";
import { StepTable } from "./step-table.js";
import { TimelineChart } from "./timeline-chart.js";
import { WaitChart } from "./wait-chart.js";

/** The full page for one state of the run. */
export function RunPage({
  run,
  isConnected,
  controls,
  problems: { list, makeProblem },
}: {
  run: Run;
  isConnected: boolean;
  controls: RunControls;
  problems: RunProblems;
}): ReactElement {
  const timeline = makeTimeline(run, list?.problems);
  return (
    <main>
      <header>
        <div>
          <h1>Estafet</h1>
          <p className="quiet">
            {run.scenario} in the factory {run.factory} · run {run.name} · version {run.version}
          </p>
        </div>
        <div className="run-state">
          <StateMark state={run.state} text={runStateText[run.state]} />
          <span className="clock" aria-label="Clock of the run">
            {formatTime(run.endedAt ?? run.time)}
          </span>
        </div>
      </header>

      {!isConnected && (
        <p className="message" role="status">
          There is no connection to the scheduler. The page shows the last known state, and it
          connects again automatically.
        </p>
      )}
      {run.error && (
        <p className="message message-error" role="alert">
          <strong>The run failed{run.error.device !== null && ` at ${run.error.device}`}.</strong>{" "}
          {run.error.reason}
        </p>
      )}

      <section aria-labelledby="timeline-title">
        <h2 id="timeline-title">Timeline</h2>
        <TimelineChart timeline={timeline} time={run.time} />
      </section>

      <div className="columns columns-wide">
        <section aria-labelledby="plans-title">
          <h2 id="plans-title">Plans</h2>
          <PlanList marks={timeline.marks} />
        </section>
        {findWaits(run).map((group) => {
          const { after, before } = group.limit;
          return (
            <section key={`${after} ${before}`} aria-label={`Time from ${after} to ${before}`}>
              <h2>
                Time from {after} to {before}
              </h2>
              <WaitChart group={group} />
            </section>
          );
        })}
      </div>

      <div className="columns">
        <section aria-labelledby="parts-title">
          <h2 id="parts-title">Parts</h2>
          <ReleaseButtons run={run} isConnected={isConnected} controls={controls} />
          <PartList parts={run.parts} />
        </section>
        <section aria-labelledby="devices-title">
          <h2 id="devices-title">Devices</h2>
          <dl>
            {run.devices.map((device) => (
              <div key={device.name}>
                <dt>
                  {device.name}{" "}
                  <span className="quiet">
                    {device.vendor} {device.model}
                  </span>
                </dt>
                <dd>
                  <StateMark state={device.state} text={deviceStateText[device.state]} />
                </dd>
              </div>
            ))}
          </dl>
        </section>
        {list !== undefined && (
          <section className="problems" aria-labelledby="problems-title">
            <h2 id="problems-title">Problems</h2>
            <ProblemPanel
              run={run}
              isConnected={isConnected}
              list={list}
              makeProblem={makeProblem}
            />
          </section>
        )}
        {run.vehicles.length > 0 && (
          <section aria-labelledby="vehicles-title">
            <h2 id="vehicles-title">Vehicles</h2>
            <dl>
              {run.vehicles.map((vehicle) => (
                <div key={vehicle.name}>
                  <dt>
                    {vehicle.name}{" "}
                    <span className="quiet">
                      {vehicle.vendor} {vehicle.model}
                    </span>
                    <div className="quiet">
                      {describeVehicle(vehicle, hasFailedTrip(run, vehicle))}
                    </div>
                  </dt>
                  <dd>
                    <StateMark state={vehicle.state} text={deviceStateText[vehicle.state]} />
                  </dd>
                </div>
              ))}
            </dl>
          </section>
        )}
      </div>

      {run.steps.length > 0 && (
        <section aria-labelledby="steps-title">
          <h2 id="steps-title">Steps</h2>
          <StepTable steps={run.steps} />
        </section>
      )}
    </main>
  );
}

/** The run goes on until all other active steps end, also when a vehicle does not drive any more. */
function hasFailedTrip({ steps }: Run, { name }: Vehicle): boolean {
  return steps.some(({ state, vehicle }) => state === "FAILED" && vehicle === name);
}
