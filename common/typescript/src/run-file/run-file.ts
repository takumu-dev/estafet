import { readFileSync } from "node:fs";

import { z } from "zod";

/** Why a run file cannot be used. */
export interface NotValid {
  readonly kind: "not_valid";
  readonly message: string;
}

/**
 * Reads the settings of one device from a run file. `readSettings` gets the text of the file and the
 * name of the device.
 */
export function readSettingsFile<Settings>(
  path: string,
  device: string,
  readSettings: (text: string, device: string) => Settings | NotValid,
): Settings | NotValid {
  let text: string;
  try {
    text = readFileSync(path, "utf8");
  } catch (error) {
    return notValid(`The run file cannot be read: ${String(error)}`);
  }
  return readSettings(text, device);
}

/** Reads the data that a program needs from the text of a run file. */
export function parseRunFile<Data>(
  text: string,
  schema: z.ZodType<Data>,
): { readonly kind: "data"; readonly data: Data } | NotValid {
  let content: unknown;
  try {
    content = JSON.parse(text);
  } catch (error) {
    return notValid(`The run file is not JSON: ${String(error)}`);
  }
  const file = schema.safeParse(content);
  return file.success ? { kind: "data", data: file.data } : notValid(z.prettifyError(file.error));
}

export function notValid(message: string): NotValid {
  return { kind: "not_valid", message };
}
