import type { ReactElement } from "react";
import { RunPage } from "./components/run-page.js";
import type { ProblemSource } from "./problem-source.js";
import type { RunControls, RunSource } from "./run-source.js";
import { useProblems } from "./use-problems.js";
import { useRun } from "./use-run.js";

export function App({
  source,
  controls,
  world,
}: {
  source: RunSource;
  controls: RunControls;
  world: ProblemSource;
}): ReactElement {
  const { run, isConnected } = useRun(source);
  const problems = useProblems(world, run, isConnected);
  if (!run) {
    return (
      <main>
        <h1>Estafet</h1>
        <p role="status">The page connects to the scheduler.</p>
      </main>
    );
  }
  return <RunPage run={run} isConnected={isConnected} controls={controls} problems={problems} />;
}
