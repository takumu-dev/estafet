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

export function productName({ vendor, model }: { vendor: string; model: string }): string {
  return `${vendor} ${model}`;
}

/** The address that the start command gives to a simulated device of a product. */
export function addressOf(product: Product, name: string): string {
  return (product.address ?? "")
    .replaceAll("{name}", name)
    .replaceAll("{ros_name}", name.replaceAll("-", "_"));
}

export function findProduct(
  products: readonly Product[],
  kind: ProductKind,
  { vendor, model }: { vendor: string; model: string },
): Product | undefined {
  return products.find(
    (product) => product.kind === kind && product.vendor === vendor && product.model === model,
  );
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
