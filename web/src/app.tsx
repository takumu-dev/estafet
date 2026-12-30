import type { ReactElement } from "react";
import { RunPage } from "./components/run-page.js";
import type { RunControls, RunSource } from "./run-source.js";
import { useRun } from "./use-run.js";

export function App({
  source,
  controls,
}: {
  source: RunSource;
  controls: RunControls;
}): ReactElement {
  const { run, isConnected } = useRun(source);
  if (!run) {
    return (
      <main>
        <h1>Estafet</h1>
        <p role="status">The page connects to the scheduler.</p>
      </main>
    );
  }
  return <RunPage run={run} isConnected={isConnected} controls={controls} />;
}
