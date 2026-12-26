import { readFileSync } from "node:fs";

import { z } from "zod";

/** The data that this program needs from the run file. See api/run-file/run.schema.json. */
const runFile = z.object({
  run: z.string(),
  machines: z.array(z.object({ name: z.string(), type: z.string() })),
  programs: z.array(
    z.object({ machine_type: z.string(), number: z.int(), duration: z.number().positive() }),
  ),
});

export type RunSettings =
  | {
      readonly kind: "settings";
      readonly run: string;
      /** The time of each program in seconds. */
      readonly durations: ReadonlyMap<number, number>;
    }
  | { readonly kind: "not_valid"; readonly message: string };

/** Reads the settings of one inspection machine from a run file. */
export function readSettingsFile(path: string, machine: string): RunSettings {
  let text: string;
  try {
    text = readFileSync(path, "utf8");
  } catch (error) {
    return { kind: "not_valid", message: `The run file cannot be read: ${String(error)}` };
  }
  return readSettings(text, machine);
}

/** Reads the settings of one inspection machine from the text of a run file. */
export function readSettings(text: string, machine: string): RunSettings {
  let content: unknown;
  try {
    content = JSON.parse(text);
  } catch (error) {
    return { kind: "not_valid", message: `The run file is not JSON: ${String(error)}` };
  }
  const file = runFile.safeParse(content);
  if (!file.success) {
    return { kind: "not_valid", message: z.prettifyError(file.error) };
  }
  const { run, machines, programs } = file.data;
  if (!machines.some(({ name, type }) => name === machine && type === "inspection")) {
    return { kind: "not_valid", message: `The run has no inspection machine ${machine}.` };
  }
  const durations = new Map(
    programs
      .filter(({ machine_type }) => machine_type === "inspection")
      .map(({ number, duration }) => [number, duration]),
  );
  return { kind: "settings", run, durations };
}
