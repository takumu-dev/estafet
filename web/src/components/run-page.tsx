import type { ReactElement } from "react";
import type { Run, Vehicle } from "../run.js";
import { describeVehicle, deviceStateText, formatTime, runStateText } from "../text.js";
import { StateMark } from "./state-mark.js";
import { StepTable } from "./step-table.js";
import { TimelineChart } from "./timeline-chart.js";

/** The full page for one state of the run. */
export function RunPage({ run, isConnected }: { run: Run; isConnected: boolean }): ReactElement {
  const plan = run.plans.at(-1);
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
        {plan ? (
          <p className="quiet">
            Plan {plan.number}, made at {formatTime(plan.madeAt)}: {plan.reason}
          </p>
        ) : (
          <p className="quiet">There is no plan until all devices are ready.</p>
        )}
        <TimelineChart run={run} />
      </section>

      {run.steps.length > 0 && (
        <section aria-labelledby="steps-title">
          <h2 id="steps-title">Steps</h2>
          <StepTable steps={run.steps} />
        </section>
      )}

      <div className="columns">
        <section aria-labelledby="parts-title">
          <h2 id="parts-title">Parts</h2>
          <dl>
            {run.parts.map((part) => (
              <div key={part.name}>
                <dt>
                  {part.name} <span className="quiet">type {part.type}</span>
                </dt>
                <dd>{part.place}</dd>
              </div>
            ))}
          </dl>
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
    </main>
  );
}

/** The run goes on until all other active steps end, also when a vehicle does not drive any more. */
function hasFailedTrip({ steps }: Run, { name }: Vehicle): boolean {
  return steps.some(({ state, vehicle }) => state === "FAILED" && vehicle === name);
}
