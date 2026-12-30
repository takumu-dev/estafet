// Writes the definition of the API into a source file. The program gives it to its clients, and the
// image of the program does not have the folder api/.
import { mkdirSync, readFileSync, writeFileSync } from "node:fs";

const wsdl = readFileSync(
  new URL("../../../api/storage-soap/storage.wsdl", import.meta.url),
  "utf8",
);
const folder = new URL("../src/generated/", import.meta.url);
mkdirSync(folder, { recursive: true });
writeFileSync(
  new URL("wsdl.ts", folder),
  `/** The text of api/storage-soap/storage.wsdl. */\nexport const wsdl: string = ${JSON.stringify(wsdl)};\n`,
);
