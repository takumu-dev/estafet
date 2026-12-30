import { readFileSync } from "node:fs";
import { buildSchema, isEnumType, parse, validate } from "graphql";
import { describe, expect, it } from "vitest";
import {
  deviceStates,
  partStates,
  releaseQuery,
  runEventsQuery,
  runQuery,
  runStates,
  stepStates,
  stepTasks,
} from "./run.js";

const schema = buildSchema(
  readFileSync(new URL("../../api/scheduler/schema.graphql", import.meta.url), "utf8"),
);

describe("the requests of the page", () => {
  it.each([runQuery, runEventsQuery, releaseQuery])("obey the schema of the scheduler", (query) => {
    expect(validate(schema, parse(query))).toEqual([]);
  });

  it.each([
    ["RunState", runStates],
    ["StepState", stepStates],
    ["StepTask", stepTasks],
    ["PartState", partStates],
    ["DeviceState", deviceStates],
  ])("know all values of %s", (name, values) => {
    const type = schema.getType(name);

    expect(isEnumType(type) && type.getValues().map((value) => value.name)).toEqual(values);
  });
});
