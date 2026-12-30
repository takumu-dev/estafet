import { useState, type ReactElement } from "react";
import type { Addition } from "../additions.js";
import { placeTypes, type Factory } from "../factory.js";
import { floorObjects } from "../objects.js";
import { productText, type Product, type ProductKind } from "../products.js";
import { capitalize, placeTypeText } from "../text.js";
import { SelectField } from "./fields.js";

interface Choice {
  readonly text: string;
  readonly group: string;
  /** Makes the addition for an area. It is undefined when the factory cannot have the object now. */
  readonly make: (area: string) => Addition | undefined;
  /** Why the factory cannot have the object now. */
  readonly refusal?: string | undefined;
  readonly needsArea: boolean;
}

/** The user selects what the factory gets, and in which area. */
export function AddForm({
  factory,
  products,
  onAdd,
}: {
  factory: Factory;
  products: readonly Product[];
  onAdd: (addition: Addition) => void;
}): ReactElement {
  const areas = Object.keys(factory.areas);
  const [selectedArea, setSelectedArea] = useState(areas[0] ?? "");
  const [selectedText, setSelectedText] = useState<string>();
  // The user can remove or rename the selected area.
  const area = areas.includes(selectedArea) ? selectedArea : (areas[0] ?? "");
  const choices = choicesOf(factory, products, area);
  const choice = choices.find((one) => one.text === selectedText) ?? choices[0];
  const groups = [...new Set(choices.map((one) => one.group))];
  return (
    <section aria-labelledby="add-title">
      <h2 id="add-title">Add an object</h2>
      <form
        className="fields"
        onSubmit={(event) => {
          event.preventDefault();
          const addition = choice?.make(area);
          if (addition) {
            onAdd(addition);
          }
        }}
      >
        <div className="field">
          <label htmlFor="add-object">Object</label>
          <select
            id="add-object"
            value={choice?.text}
            onChange={(event) => {
              setSelectedText(event.currentTarget.value);
            }}
          >
            {groups.map((group) => (
              <optgroup key={group} label={group}>
                {choices
                  .filter((one) => one.group === group)
                  .map((one) => (
                    <option key={one.text}>{one.text}</option>
                  ))}
              </optgroup>
            ))}
          </select>
        </div>
        {choice?.needsArea === true && (
          <SelectField
            label="Area"
            value={area}
            options={areas.map((name) => ({ value: name, text: name }))}
            onChange={setSelectedArea}
          />
        )}
        {choice?.refusal !== undefined && <p className="quiet">{choice.refusal}</p>}
        <button type="submit" disabled={!choice || choice.refusal !== undefined}>
          Add
        </button>
      </form>
    </section>
  );
}

function choicesOf(factory: Factory, products: readonly Product[], area: string): Choice[] {
  const ofKind = (kind: ProductKind): Product[] =>
    products.filter((product) => product.kind === kind);
  const [manager] = ofKind("FLEET_MANAGER");
  const hasDock = floorObjects(factory).some((object) => object.kind === "dock");
  const hasStorage = factory.areas[area]?.storage !== undefined;
  return [
    ...ofKind("MACHINE").map((product) => ({
      text: `${capitalize(product.type ?? "machine")}: ${productText(product, products)}`,
      group: "Machines",
      needsArea: true,
      make: (name: string) => ({ kind: "machine" as const, area: name, product }),
    })),
    ...placeTypes.map((type) => ({
      text: placeTypeText[type],
      group: "Places",
      needsArea: true,
      make: (name: string) => ({ kind: "places" as const, area: name, type }),
    })),
    ...ofKind("STORAGE_ROBOT").map((product) => ({
      text: `Storage rack: ${productText(product, products)}`,
      group: "Places",
      needsArea: true,
      refusal: hasStorage ? `The area ${area} already has a storage rack.` : undefined,
      make: (name: string) => ({ kind: "storage" as const, area: name, product }),
    })),
    {
      text: "Dock",
      group: "Transport",
      needsArea: true,
      make: (name) => ({ kind: "dock", area: name }),
    },
    ...ofKind("VEHICLE").map((product) => ({
      text: `Vehicle: ${productText(product, products)}`,
      group: "Transport",
      needsArea: false,
      refusal: hasDock ? undefined : "A vehicle needs a dock. Add a dock first.",
      make: () => manager && { kind: "vehicle" as const, product, manager },
    })),
    ...ofKind("ARM").map((product) => ({
      text: `Area with the arm ${productText(product, products)}`,
      group: "Areas",
      needsArea: false,
      make: () => ({ kind: "area" as const, product }),
    })),
  ];
}
