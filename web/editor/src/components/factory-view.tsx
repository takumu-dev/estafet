import { useEffect, useReducer, useState, type ReactElement } from "react";
import { add, type Addition, type Surroundings } from "../additions.js";
import {
  canRemove,
  moveTo,
  moveVehicle,
  removeObject,
  renameObject,
  turnObject,
} from "../changes.js";
import type { EditorSource, FactorySummary } from "../editor-source.js";
import { hasChanges, reduce, startEditing } from "../editor-state.js";
import type { Factory, PlannedTimes } from "../factory.js";
import { allObjects, startAt, type FactoryObject } from "../objects.js";
import type { Product } from "../products.js";
import { messageOf, useCheck } from "../use-check.js";
import { AddForm } from "./add-form.js";
import { ErrorList, HintList, ScenarioList } from "./check-results.js";
import { CopyForm } from "./copy-form.js";
import { FloorPlan } from "./floor-plan.js";
import { ObjectPanel } from "./object-panel.js";
import { StartCommand } from "./start-command.js";

interface FactoryViewProps {
  source: EditorSource;
  summary: FactorySummary;
  /** The factory in the file. */
  factory: Factory;
  /** The revision of this file. */
  revision: string;
  products: readonly Product[];
  plannedTimes: Partial<PlannedTimes>;
  /** The page shows the start command from the start, because the factory is a new copy. */
  isNew: boolean;
  onChanges: (hasChanges: boolean) => void;
  onCopied: (name: string) => void;
  onSaved: () => void;
}

/** Why a factory was not saved. After the next change, the reasons can be different. */
interface Refusal {
  readonly factory: Factory;
  readonly reasons: readonly string[];
}

/** One factory with all that the user can do with it. */
export function FactoryView(props: FactoryViewProps): ReactElement {
  const { source, summary, products, plannedTimes, onChanges, onCopied, onSaved } = props;
  const { isReadOnly } = summary;
  const [state, dispatch] = useReducer(reduce, props.factory, startEditing);
  const [isCopying, setIsCopying] = useState(false);
  const [isSaving, setIsSaving] = useState(false);
  const [isSaved, setIsSaved] = useState(props.isNew);
  const [revision, setRevision] = useState(props.revision);
  const [refusal, setRefusal] = useState<Refusal>();

  const factory = state.history.present;
  const { checked, factory: checkedFactory, failure } = useCheck(source, factory);
  const isChecked = checkedFactory === factory;
  const isChanged = hasChanges(state);
  // After Undo, there can be no such object.
  const selected = allObjects(factory).find((object) => object.path === state.selected);

  useEffect(() => {
    onChanges(isChanged);
    if (!isChanged) {
      return undefined;
    }
    const warn = (event: BeforeUnloadEvent): void => {
      event.preventDefault();
    };
    window.addEventListener("beforeunload", warn);
    return () => {
      window.removeEventListener("beforeunload", warn);
    };
  }, [isChanged, onChanges]);

  const change = (next: Factory, field?: string, path = state.selected): void => {
    dispatch({
      kind: "change",
      factory: next,
      field: field === undefined ? undefined : `${path ?? ""} ${field}`,
    });
  };

  const remove = (object: FactoryObject): void => {
    if (canRemove(factory, object)) {
      change(removeObject(factory, object));
      dispatch({ kind: "select", path: undefined });
    }
  };

  const addObject = (addition: Addition): void => {
    const around: Surroundings = { placeNames: checked.placeNames, plannedTimes };
    const added = add(factory, addition, around);
    if (added) {
      dispatch({ kind: "change", factory: added.factory, select: added.path });
    }
  };

  const save = async (name: string, isNew: boolean): Promise<void> => {
    setIsSaving(true);
    setRefusal(undefined);
    try {
      const result = await source.saveFactory(name, factory, isNew ? undefined : revision);
      if (result.kind === "refused") {
        setRefusal({ factory, reasons: result.errors.map((error) => error.text) });
      } else if (isNew) {
        onCopied(name);
      } else {
        dispatch({ kind: "saved", factory });
        setRevision(result.revision);
        onSaved();
        setIsSaved(true);
      }
    } catch (error) {
      setRefusal({ factory, reasons: [messageOf(error)] });
    } finally {
      setIsSaving(false);
    }
  };

  // The program checks the factory again when it saves it, so the user does not wait for the check.
  const canSave = checked.errors.length === 0 && !isSaving;
  return (
    <>
      <div className="toolbar" role="toolbar" aria-label="Changes">
        {!isReadOnly && (
          <>
            <button
              type="button"
              disabled={state.history.past.length === 0}
              onClick={() => {
                dispatch({ kind: "undo" });
              }}
            >
              Undo
            </button>
            <button
              type="button"
              disabled={state.history.future.length === 0}
              onClick={() => {
                dispatch({ kind: "redo" });
              }}
            >
              Redo
            </button>
          </>
        )}
        <button
          type="button"
          className={isReadOnly ? "button-main" : undefined}
          onClick={() => {
            setIsCopying(true);
          }}
        >
          Make a copy
        </button>
        {!isReadOnly && (
          <button
            type="button"
            className="button-main"
            disabled={!canSave || !isChanged}
            onClick={() => {
              void save(summary.name, false);
            }}
          >
            Save
          </button>
        )}
        <span className="quiet" role="status">
          {statusText(isReadOnly, isChanged, isChecked, checked.errors.length > 0)}
        </span>
      </div>

      {isCopying && (
        <CopyForm
          onCopy={(name) => {
            void save(name, true);
          }}
          onCancel={() => {
            setIsCopying(false);
            setRefusal(undefined);
          }}
        />
      )}
      {refusal?.factory === factory && (
        <div className="message message-error" role="alert">
          <strong>The factory is not saved.</strong>
          {refusal.reasons.map((reason) => (
            <p key={reason}>{reason}</p>
          ))}
        </div>
      )}
      {failure !== undefined && (
        <p className="message message-error" role="alert">
          <strong>The editor cannot check the factory.</strong> {failure}
        </p>
      )}
      {isReadOnly && !isCopying && (
        <p className="message">
          Nobody can change the standard factory. Make a copy with a new name, and change the copy.
        </p>
      )}

      <div className="editor">
        <div className="editor-plan">
          <section aria-label="Floor plan">
            <FloorPlan
              factory={factory}
              checked={checked}
              selected={selected?.path}
              isReadOnly={isReadOnly}
              onSelect={(path) => {
                if (path !== state.selected) {
                  dispatch({ kind: "select", path });
                }
              }}
              onMove={(object, position, field) => {
                change(moveTo(factory, object, position), field, object.path);
              }}
              onStart={(vehicle, dock) => {
                change(moveVehicle(factory, vehicle.entry, startAt(dock.area, dock.name)));
              }}
              onTurn={(object) => {
                if ("area" in object && object.kind !== "arm") {
                  change(turnObject(factory, object, (object.entry.turn ?? 0) + 90));
                }
              }}
              onRemove={remove}
            />
            {!isReadOnly && (
              <p className="quiet plan-help">
                Move an object with the mouse or the arrow keys. R turns it, and Delete removes it.
                Move the name of an area to move the full area.
              </p>
            )}
          </section>
        </div>
        <div className="editor-side">
          {isSaved && !isChanged && (
            <StartCommand name={summary.name} scenarios={checked.scenarios} />
          )}
          {!isReadOnly && <AddForm factory={factory} products={products} onAdd={addObject} />}
          {checkedFactory && failure === undefined && (
            <ErrorList
              errors={checked.errors}
              onSelect={(error) => {
                dispatch({ kind: "select", path: checked.objectOf(error, factory)?.path });
              }}
            />
          )}
          {selected && (
            <ObjectPanel
              factory={factory}
              object={selected}
              products={products}
              errors={checked.errorsOf(selected)}
              isReadOnly={isReadOnly}
              onChange={change}
              onRename={(name) => {
                dispatch({
                  kind: "change",
                  factory: renameObject(factory, selected, name, products),
                  // The path of an area has its name.
                  select: selected.kind === "area" ? `$.areas.${name}` : selected.path,
                });
              }}
              onRemove={() => {
                remove(selected);
              }}
            />
          )}
          <HintList hints={checked.hints} />
          <ScenarioList scenarios={checked.scenarios} />
        </div>
      </div>
    </>
  );
}

function statusText(
  isReadOnly: boolean,
  isChanged: boolean,
  isChecked: boolean,
  hasErrors: boolean,
): string {
  if (!isChecked) {
    return "The editor checks the factory.";
  }
  if (isReadOnly) {
    return "Read-only";
  }
  if (!isChanged) {
    return "All changes are saved.";
  }
  return hasErrors
    ? "There are changes that are not saved. Correct the errors first."
    : "There are changes that are not saved.";
}
