import type { FastifyServerOptions } from "fastify";

/** Gives the log lines the same fields as those of the other programs. */
export function loggerOptions(
  program: string,
  run: string,
): NonNullable<FastifyServerOptions["logger"]> {
  return {
    base: { program, run },
    messageKey: "message",
    timestamp: () => `,"time":"${new Date().toISOString()}"`,
    formatters: { level: (level) => ({ level }) },
  };
}

/** Waits until somebody stops the program. */
export async function untilStopped(): Promise<void> {
  await new Promise<void>((resolve) => {
    for (const signal of ["SIGTERM", "SIGINT"] as const) {
      process.once(signal, () => {
        resolve();
      });
    }
  });
}
