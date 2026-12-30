import type { ReactElement } from "react";
import {
  canRemove,
  moveTo,
  moveVehicle,
  renameRobot,
  selectProduct,
  setAccepts,
  setCells,
  setPlaces,
  takenNames,
  turnObject,
} from "../changes.js";
import type { FactoryError } from "../editor-source.js";
import { placeTypes, type Factory, type Position } from "../factory.js";
import {
  deviceOf,
  floorObjects,
  startAt,
  type FactoryObject,
  type FloorObject,
} from "../objects.js";
import { productKey, productText, type Product, type ProductKind } from "../products.js";
import { kindText, placeTypeText } from "../text.js";
import { AcceptsFields } from "./accepts-fields.js";
import { NameField, NumberField, SelectField } from "./fields.js";

const productKinds: Partial<Record<FactoryObject["kind"], ProductKind>> = {
  arm: "ARM",
  machine: "MACHINE",
  storage: "STORAGE_ROBOT",
  "fleet manager": "FLEET_MANAGER",
  vehicle: "VEHICLE",
};

interface ObjectPanelProps {
  factory: Factory;
  object: FactoryObject;
  products: readonly Product[];
  errors: readonly FactoryError[];
  isReadOnly: boolean;
  /** `field` is the same for all changes that the user makes in one field in sequence. */
  onChange: (factory: Factory, field?: string) => void;
  onRename: (name: string) => void;
  onRemove: () => void;
}

/** All that the user can change at the selected object. */
export function ObjectPanel(props: ObjectPanelProps): ReactElement {
  const { factory, object, products, errors, isReadOnly, onChange, onRename, onRemove } = props;
  const device = deviceOf(object);
  return (
    <section aria-labelledby="object-title">
      <h2 id="object-title">
        {kindText[object.kind]} {object.name}
      </h2>
      {errors.map((error) => (
        <p className="message message-error" key={error.text}>
          {error.text}
        </p>
      ))}
      <fieldset className="fields" disabled={isReadOnly}>
        <NameField
          key={object.path}
          label="Name"
          value={object.name}
          taken={takenNames(factory, object)}
          onChange={onRename}
        />
        <ProductField {...props} />
        {object.kind === "vehicle" && (
          <SelectField
            label="Dock at the start"
            value={object.entry.start}
            options={dockOptions(factory, object.entry.start)}
            onChange={(start) => {
              onChange(moveVehicle(factory, object.entry, start));
            }}
          />
        )}
        {object.kind === "storage" && (
          <>
            <NameField
              key={`${object.path}.robot`}
              label="Name of the robot"
              value={object.entry.robot.name}
              onChange={(name) => {
                onChange(renameRobot(factory, object, name, products));
              }}
            />
            <div className="field-pair">
              <NumberField
                label="Rows"
                value={object.entry.rows}
                min={2}
                max={6}
                isWhole
                onChange={(rows) => {
                  onChange(setCells(factory, object, { rows }), "rows");
                }}
                onRestore={() => {
                  onChange(factory, "rows");
                }}
              />
              <NumberField
                label="Columns"
                value={object.entry.columns}
                min={2}
                max={12}
                isWhole
                onChange={(columns) => {
                  onChange(setCells(factory, object, { columns }), "columns");
                }}
                onRestore={() => {
                  onChange(factory, "columns");
                }}
              />
            </div>
          </>
        )}
        {object.kind === "places" && (
          <>
            <SelectField
              label="Use"
              value={object.entry.type}
              options={placeTypes.map((type) => ({ value: type, text: placeTypeText[type] }))}
              onChange={(value) => {
                const type = placeTypes.find((one) => one === value);
                if (type) {
                  onChange(setPlaces(factory, object, { type }));
                }
              }}
            />
            <NumberField
              label="Number of places"
              value={object.entry.count}
              min={1}
              max={20}
              isWhole
              onChange={(count) => {
                onChange(setPlaces(factory, object, { count }), "count");
              }}
              onRestore={() => {
                onChange(factory, "count");
              }}
            />
          </>
        )}
        {"area" in object && (
          <PositionFields factory={factory} object={object} onChange={onChange} />
        )}
        {device && object.kind !== "fleet manager" && (
          <AcceptsFields
            accepts={device.accepts ?? {}}
            onChange={(accepts, field) => {
              onChange(setAccepts(factory, object, accepts), field);
            }}
            onRestore={(field) => {
              onChange(factory, field);
            }}
          />
        )}
        {!isReadOnly && (
          <button
            type="button"
            className="button-danger"
            disabled={!canRemove(factory, object)}
            onClick={onRemove}
          >
            {removeText(object)}
          </button>
        )}
      </fieldset>
    </section>
  );
}

function removeText(object: FactoryObject): string {
  switch (object.kind) {
    case "arm":
      return `Remove the area ${object.area}`;
    case "fleet manager":
      return "Remove all vehicles";
    case "area":
    case "machine":
    case "places":
    case "dock":
    case "storage":
    case "vehicle":
      return `Remove ${object.name}`;
  }
}

function dockOptions(factory: Factory, start: string): { value: string; text: string }[] {
  const docks = floorObjects(factory)
    .filter((object) => object.kind === "dock")
    .map((dock) => ({ value: startAt(dock.area, dock.name), text: `${dock.area}, ${dock.name}` }));
  return docks.some((dock) => dock.value === start)
    ? docks
    : [{ value: start, text: `${start} (it is not in the factory)` }, ...docks];
}

/** The user selects a vendor and a model. The plugin and the address change with them. */
function ProductField({
  factory,
  object,
  products,
  onChange,
}: ObjectPanelProps): ReactElement | null {
  const kind = productKinds[object.kind];
  const device = object.kind === "vehicle" ? object.entry : deviceOf(object);
  if (!kind || !device) {
    return null;
  }
  const current = productKey(device);
  const own = products.filter((product) => product.kind === kind);
  const isKnown = own.some((product) => productKey(product) === current);
  return (
    <>
      <SelectField
        label={object.kind === "storage" ? "Robot" : "Product"}
        value={current}
        options={[
          ...(isKnown ? [] : [{ value: current, text: productText(device, own) }]),
          ...own.map((product) => ({
            value: productKey(product),
            text: productText(product, own) + (product.type === null ? "" : ` (${product.type})`),
          })),
        ]}
        onChange={(value) => {
          const product = own.find((one) => productKey(one) === value);
          if (product) {
            onChange(selectProduct(factory, object, product));
          }
        }}
      />
      {"address" in device && (
        <p className="quiet">
          Plugin {deviceOf(object)?.plugin} · address {deviceOf(object)?.address}
        </p>
      )}
    </>
  );
}

function PositionFields({
  factory,
  object,
  onChange,
}: {
  factory: Factory;
  object: FloorObject;
  onChange: ObjectPanelProps["onChange"];
}): ReactElement {
  const [x, y] = object.entry.position;
  const turn = object.kind === "arm" ? undefined : (object.entry.turn ?? 0);
  const move = (position: Position, field: string): void => {
    onChange(moveTo(factory, object, position), field);
  };
  const limits = { unit: "m", min: -50, max: 50, step: 0.01 };
  return (
    <>
      <div className="field-pair">
        <NumberField
          label="x"
          {...limits}
          value={x}
          onChange={(value) => {
            move([value, y], "x");
          }}
          onRestore={() => {
            onChange(factory, "x");
          }}
        />
        <NumberField
          label="y"
          {...limits}
          value={y}
          onChange={(value) => {
            move([x, value], "y");
          }}
          onRestore={() => {
            onChange(factory, "y");
          }}
        />
      </div>
      {turn !== undefined && (
        <div className="turn">
          <NumberField
            label="Turn"
            unit="degrees"
            value={turn}
            min={-360}
            max={360}
            onChange={(value) => {
              onChange(turnObject(factory, object, value), "turn");
            }}
            onRestore={() => {
              onChange(factory, "turn");
            }}
          />
          <button
            type="button"
            aria-label="Turn left"
            title="Turn left"
            onClick={() => {
              onChange(turnObject(factory, object, turn + 90));
            }}
          >
            ↺
          </button>
          <button
            type="button"
            aria-label="Turn right"
            title="Turn right"
            onClick={() => {
              onChange(turnObject(factory, object, turn - 90));
            }}
          >
            ↻
          </button>
        </div>
      )}
    </>
  );
}
