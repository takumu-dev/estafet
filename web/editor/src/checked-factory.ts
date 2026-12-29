import type { FactoryCheck, FactoryError, Shape } from "./editor-source.js";
import type { Factory } from "./factory.js";
import { allObjects, keyOf, objectAt, type FactoryObject } from "./objects.js";

/** What the last check found, for the factory that the user sees now. */
export interface CheckedFactory {
  readonly errors: readonly FactoryError[];
  /** What can be a problem in some runs. */
  readonly hints: readonly string[];
  readonly scenarios: FactoryCheck["scenarios"];
  /** The names of all places. */
  readonly placeNames: ReadonlySet<string>;
  shapeOf(object: FactoryObject): Shape | undefined;
  errorsOf(object: FactoryObject): readonly FactoryError[];
  /** The object with an error. It is undefined when the error is not at an object. */
  objectOf(error: FactoryError, factory: Factory): FactoryObject | undefined;
}

export const notChecked: CheckedFactory = {
  errors: [],
  hints: [],
  scenarios: [],
  placeNames: new Set(),
  shapeOf: () => undefined,
  errorsOf: () => [],
  objectOf: () => undefined,
};

/**
 * Connects the result of a check to the objects. The user can add and remove objects before the
 * next check is complete, so the page finds each object with its name and not only with its path.
 *
 * A factory that does not obey the schema has no shapes. The page then uses the `last` ones.
 */
export function connectCheck(
  factory: Factory,
  check: FactoryCheck,
  last: CheckedFactory,
): CheckedFactory {
  const older = check.objects.length > 0 ? notChecked : last;
  const shapes = new Map(check.objects.map((shape) => [shape.path, shape]));
  const shapesByKey = new Map(
    allObjects(factory).flatMap((object) => {
      const shape = shapes.get(object.path);
      return shape ? [[keyOf(object), shape] as const] : [];
    }),
  );
  const errorsByKey = new Map<string, FactoryError[]>();
  for (const error of check.errors) {
    const keys = error.paths.flatMap((path) => {
      const object = objectAt(factory, path);
      return object ? [keyOf(object)] : [];
    });
    for (const key of new Set(keys)) {
      errorsByKey.set(key, [...(errorsByKey.get(key) ?? []), error]);
    }
  }
  return {
    errors: check.errors,
    hints: check.hints,
    scenarios: check.scenarios,
    placeNames: new Set(check.objects.flatMap((shape) => shape.places.map((place) => place.name))),
    shapeOf: (object) =>
      shapesByKey.get(keyOf(object)) ??
      // The object has a new name.
      shapes.get(object.path) ??
      older.shapeOf(object),
    errorsOf: (object) => errorsByKey.get(keyOf(object)) ?? [],
    objectOf(error, current) {
      const [path] = error.paths;
      const object = path === undefined ? undefined : objectAt(factory, path);
      const key = object && keyOf(object);
      return allObjects(current).find((one) => keyOf(one) === key);
    },
  };
}
