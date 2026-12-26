import type { ReactElement } from "react";
import { RunPage } from "./components/run-page.js";
import type { RunSource } from "./run-source.js";
import { useRun } from "./use-run.js";

export function App({ source }: { source: RunSource }): ReactElement {
  const { run, isConnected } = useRun(source);
  if (!run) {
    return (
      <main>
        <h1>Estafet</h1>
        <p role="status">The page connects to the scheduler.</p>
      </main>
    );
  }
  return <RunPage run={run} isConnected={isConnected} />;
}
