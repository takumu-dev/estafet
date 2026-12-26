import { z } from "zod";

/** The data of a run that the page needs. Times are in seconds on the clock of the run. */
export const runQuery = /* GraphQL */ `
  query Run {
    run {
      name
      version
      factory
      scenario
      state
      time
      startedAt
      endedAt
      error {
        device
        reason
      }
      plans {
        number
        reason
        madeAt
      }
      steps {
        state
        startedAt
        endedAt
        failure
        planned {
          number
          part
          device
          from
          to
          program
          start
          end
        }
      }
      parts {
        name
        type
        place
      }
      devices {
        name
        vendor
        model
        state
      }
    }
  }
`;

export const runEventsQuery = /* GraphQL */ `
  subscription RunEvents {
    runEvents {
      kind
    }
  }
`;

export const runStates = ["WAITING", "RUNNING", "DONE", "FAILED", "STOPPED"] as const;
export const stepStates = ["PLANNED", "RUNNING", "DONE", "FAILED"] as const;
export const deviceStates = ["CONNECTING", "READY", "BUSY"] as const;

const stepSchema = z.object({
  state: z.enum(stepStates),
  startedAt: z.number().nullable(),
  endedAt: z.number().nullable(),
  failure: z.string().nullable(),
  planned: z.object({
    number: z.int(),
    part: z.string(),
    device: z.string(),
    from: z.string().nullable(),
    to: z.string().nullable(),
    program: z.int().nullable(),
    start: z.number(),
    end: z.number(),
  }),
});

export const runSchema = z.object({
  name: z.string(),
  version: z.string(),
  factory: z.string(),
  scenario: z.string(),
  state: z.enum(runStates),
  time: z.number(),
  startedAt: z.number().nullable(),
  endedAt: z.number().nullable(),
  error: z.object({ device: z.string().nullable(), reason: z.string() }).nullable(),
  plans: z.array(z.object({ number: z.int(), reason: z.string(), madeAt: z.number() })),
  steps: z.array(stepSchema),
  parts: z.array(z.object({ name: z.string(), type: z.string(), place: z.string() })),
  devices: z.array(
    z.object({
      name: z.string(),
      vendor: z.string(),
      model: z.string(),
      state: z.enum(deviceStates),
    }),
  ),
});

export type Run = z.infer<typeof runSchema>;
export type Step = z.infer<typeof stepSchema>;
export type RunState = Run["state"];
export type StepState = Step["state"];
export type DeviceState = Run["devices"][number]["state"];
