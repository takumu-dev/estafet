// Writes the version of the product into a source file. The web page cannot read the VERSION file
// when it runs in a browser, so the version must be in the code.
import { readFileSync, writeFileSync } from "node:fs";

const version = readFileSync(new URL("../../../VERSION", import.meta.url), "utf8").trim();
writeFileSync(
  new URL("../src/version.generated.ts", import.meta.url),
  `/** The version of the product as text, for example "0.1.0". All programs have the same version. */
export const productVersion: string = ${JSON.stringify(version)};
`,
);
