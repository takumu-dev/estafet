import type { ReactElement } from "react";
import { materials, shapes, type Accepts } from "../factory.js";
import { capitalize } from "../text.js";
import { NumberField } from "./fields.js";

/** Which parts a device can do. */
export function AcceptsFields({
  accepts,
  onChange,
  onRestore,
}: {
  accepts: Accepts;
  onChange: (accepts: Accepts, field: string) => void;
  onRestore: (field: string) => void;
}): ReactElement {
  return (
    <>
      <Choice
        label="Shapes"
        all={shapes}
        selected={accepts.shapes}
        onChange={(selected) => {
          onChange({ ...accepts, shapes: selected }, "shapes");
        }}
      />
      <Choice
        label="Materials"
        all={materials}
        selected={accepts.materials}
        onChange={(selected) => {
          onChange({ ...accepts, materials: selected }, "materials");
        }}
      />
      <div className="field-pair">
        <NumberField
          label="Max width"
          unit="m"
          value={accepts.max_width}
          min={0.001}
          step={0.001}
          onChange={(value) => {
            onChange({ ...accepts, max_width: value }, "max_width");
          }}
          onRestore={() => {
            onRestore("max_width");
          }}
          onEmpty={() => {
            onChange({ ...accepts, max_width: undefined }, "max_width");
          }}
        />
        <NumberField
          label="Max mass"
          unit="kg"
          value={accepts.max_mass}
          min={0.001}
          step={0.001}
          onChange={(value) => {
            onChange({ ...accepts, max_mass: value }, "max_mass");
          }}
          onRestore={() => {
            onRestore("max_mass");
          }}
          onEmpty={() => {
            onChange({ ...accepts, max_mass: undefined }, "max_mass");
          }}
        />
      </div>
    </>
  );
}

/** Check boxes, with a minimum of one. When all are selected, the factory file has no limit. */
function Choice<Item extends string>({
  label,
  all,
  selected = [...all],
  onChange,
}: {
  label: string;
  all: readonly Item[];
  selected: readonly Item[] | undefined;
  onChange: (selected: Item[] | undefined) => void;
}): ReactElement {
  return (
    <fieldset className="choice">
      <legend>{label}</legend>
      {all.map((item) => {
        const isSelected = selected.includes(item);
        return (
          <label key={item}>
            <input
              type="checkbox"
              checked={isSelected}
              // A device that accepts nothing has no function.
              disabled={isSelected && selected.length === 1}
              onChange={() => {
                const next = all.filter((one) => (one === item) !== selected.includes(one));
                onChange(next.length === all.length ? undefined : next);
              }}
            />
            {capitalize(item)}
          </label>
        );
      })}
    </fieldset>
  );
}
