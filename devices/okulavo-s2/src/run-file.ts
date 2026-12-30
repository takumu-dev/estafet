import { notValid, type NotValid, parseRunFile } from "@estafet/common/run-file";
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
  | NotValid;

/** Reads the settings of one inspection machine from the text of a run file. */
export function readSettings(text: string, machine: string): RunSettings {
  const file = parseRunFile(text, runFile);
  if (file.kind === "not_valid") {
    return file;
  }
  const { run, machines, programs } = file.data;
  const type = machines.find(({ name }) => name === machine)?.type;
  if (type === undefined) {
    return notValid(`The run has no machine ${machine}.`);
  }
  const durations = new Map(
    programs
      .filter(({ machine_type }) => machine_type === type)
      .map(({ number, duration }) => [number, duration]),
  );
  return { kind: "settings", run, durations };
}
