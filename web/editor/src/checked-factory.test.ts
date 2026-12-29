import { describe, expect, it } from "vitest";
import { moveTo, removeObject, renameObject } from "./changes.js";
import { connectCheck, notChecked } from "./checked-factory.js";
import { exampleCheck, exampleFactory, exampleProducts } from "./example-factory.js";
import type { Factory } from "./factory.js";
import { objectAt, type FactoryObject } from "./objects.js";

function find(factory: Factory, path: string): FactoryObject {
  const object = objectAt(factory, path);
  if (!object) {
    throw new Error(`There is no object at ${path}.`);
  }
  return object;
}

const dock = "$.areas.bay.docks[0]";
const checked = connectCheck(exampleFactory, exampleCheck(exampleFactory), notChecked);

describe("the result of a check", () => {
  it("has the errors of each object", () => {
    const wrong = moveTo(exampleFactory, find(exampleFactory, dock), [0, 0]);
    const result = connectCheck(wrong, exampleCheck(wrong), notChecked);

    const [error] = result.errors;
    expect(error?.text).toBe("The objects arm-3 and dock-1 touch each other.");
    expect(result.errorsOf(find(wrong, dock))).toEqual([error]);
    expect(result.errorsOf(find(wrong, "$.areas.bay.arm"))).toEqual([error]);
    // The other dock has the same name, but it is in a different area.
    expect(result.errorsOf(find(wrong, "$.areas.machining.docks[0]"))).toEqual([]);
  });

  it("finds the object of an error in a value of the object, also after a removal", () => {
    const two = {
      ...exampleFactory,
      vehicles: [
        { name: "vehicle-0", vendor: "Trolvanti", model: "V1", start: "bay/dock-1" },
        ...(exampleFactory.vehicles ?? []),
      ],
    };
    const error = { text: "It is wrong.", paths: ["$.vehicles[1].start"] };
    const result = connectCheck(two, { ...exampleCheck(two), errors: [error] }, notChecked);

    const one = removeObject(two, find(two, "$.vehicles[0]"));
    expect(result.objectOf(error, one)).toMatchObject({ path: "$.vehicles[0]", name: "vehicle-1" });
    expect(result.objectOf({ text: "", paths: [] }, one)).toBeUndefined();
  });

  it("keeps the shape of an object with a new name", () => {
    const path = "$.areas.machining.machines[0]";
    const renamed = renameObject(exampleFactory, find(exampleFactory, path), "x", exampleProducts);
    expect(checked.shapeOf(find(renamed, path))?.path).toBe(path);
  });

  it("keeps the last shapes when the factory does not obey the schema", () => {
    const noShapes = { errors: [], hints: [], objects: [], scenarios: [] };
    const result = connectCheck(exampleFactory, noShapes, checked);
    expect(result.shapeOf(find(exampleFactory, dock))?.path).toBe(dock);
  });
});
