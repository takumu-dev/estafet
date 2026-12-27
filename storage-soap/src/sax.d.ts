// The types of the SOAP library use the package sax, which has no types.
declare module "sax" {
  import type { Duplex } from "node:stream";

  export type SAXStream = Duplex;
}
