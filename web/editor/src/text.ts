import type { PlaceType } from "./factory.js";
import type { FactoryObject } from "./objects.js";
import { productName } from "./products.js";

export const kindText: Record<FactoryObject["kind"], string> = {
  arm: "Arm",
  machine: "Machine",
  places: "Row of places",
  dock: "Dock",
  storage: "Storage rack",
  vehicle: "Vehicle",
  "fleet manager": "Fleet manager",
  area: "Area",
};

export const placeTypeText: Record<PlaceType, string> = {
  waiting: "Waiting places",
  bay: "Bay places",
  reject: "Reject places",
};

export function capitalize(text: string): string {
  return text.charAt(0).toUpperCase() + text.slice(1);
}

/** One short line that says what an object is. */
export function describeObject(object: FactoryObject): string {
  switch (object.kind) {
    case "machine":
      return `${capitalize(object.entry.type)}, ${productName(object.entry)}`;
    case "arm":
    case "vehicle":
    case "fleet manager":
      return `${kindText[object.kind]}, ${productName(object.entry)}`;
    case "places":
      return `${placeTypeText[object.entry.type]}, ${String(object.entry.count)}`;
    case "storage":
      return `Storage rack, ${String(object.entry.rows)} rows and ${String(object.entry.columns)} columns`;
    case "dock":
    case "area":
      return kindText[object.kind];
  }
}

export function countText(count: number, one: string, more: string): string {
  return `${String(count)} ${count === 1 ? one : more}`;
}
