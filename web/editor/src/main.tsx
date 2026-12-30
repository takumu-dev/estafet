import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { App } from "./app.js";
import { connectEditor } from "./editor-source.js";
import "../../src/page.css";
import "./editor.css";

const root = document.getElementById("root");
if (!root) {
  throw new Error("The page has no root element.");
}
const source = connectEditor(new URL("/graphql", window.location.href).href);
createRoot(root).render(
  <StrictMode>
    <App source={source} />
  </StrictMode>,
);
