import { z } from "zod";
import type { Device } from "./factory.js";

export const productSchema = z.object({
  kind: z.enum(["ARM", "MACHINE", "STORAGE_ROBOT", "FLEET_MANAGER", "VEHICLE"]),
  vendor: z.string(),
  model: z.string(),
  plugin: z.string().nullable(),
  type: z.string().nullable(),
  /** The address of the device, with {name} or {ros_name} in the place of its name. */
  address: z.string().nullable(),
});

export type Product = z.infer<typeof productSchema>;
export type ProductKind = Product["kind"];

/** What a product and a device of this product have. A vehicle has no plugin. */
interface ProductNames {
  readonly plugin?: string | null;
  readonly vendor: string;
  readonly model: string;
}

export function productName({ vendor, model }: ProductNames): string {
  return `${vendor} ${model}`;
}

/** What makes a product different from all others of its kind. */
export function productKey({ plugin, vendor, model }: ProductNames): string {
  return [plugin ?? "", vendor, model].join("/");
}

/** The name of a product. More than one plugin can have a simulated device for the same product. */
export function productText(product: ProductNames, products: readonly Product[]): string {
  const name = productName(product);
  const isUnique = products.every(
    (one) => productName(one) !== name || productKey(one) === productKey(product),
  );
  return isUnique ? name : `${name}, plugin ${product.plugin ?? ""}`;
}

/** The address that the start command gives to a simulated device of a product. */
export function addressOf(product: Product, name: string): string {
  return (product.address ?? "")
    .replaceAll("{name}", name)
    .replaceAll("{ros_name}", name.replaceAll("-", "_"));
}

/** Makes the entry of a new device. The user only selects the vendor and the model. */
export function makeDevice(product: Product, name: string): Device {
  return {
    name,
    vendor: product.vendor,
    model: product.model,
    plugin: product.plugin ?? "",
    address: addressOf(product, name),
  };
}
