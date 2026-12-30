import { z } from "zod";

const kindSchema = z.enum(["slow", "stopped"]);

/** A problem that a person can make. See api/problems/openapi.yaml. */
const possibleProblemSchema = z.object({
  device: z.string(),
  kind: kindSchema,
  seconds: z.number(),
});

export const problemSchema = z.object({
  number: z.number(),
  device: z.string(),
  kind: kindSchema,
  /** How much longer the process or the trip takes. */
  seconds: z.number(),
  /** All times are in seconds on the clock of the run. */
  reportedAt: z.number(),
  /** The start of the additional time, or null before it. */
  startedAt: z.number().nullable(),
  state: z.enum(["waiting", "active", "ended"]),
});

export const problemListSchema = z.object({
  /** One entry for each machine and each vehicle. */
  possible: z.array(possibleProblemSchema),
  problems: z.array(problemSchema),
});

export type PossibleProblem = z.infer<typeof possibleProblemSchema>;
export type Problem = z.infer<typeof problemSchema>;
export type ProblemList = z.infer<typeof problemListSchema>;
