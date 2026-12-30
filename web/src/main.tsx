import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { App } from "./app.js";
import { connectScheduler } from "./run-source.js";
import "./page.css";

const root = document.getElementById("root");
if (!root) {
  throw new Error("The page has no root element.");
}
const scheduler = connectScheduler(new URL("/graphql", window.location.href).href);
createRoot(root).render(
  <StrictMode>
    <App source={scheduler} controls={scheduler} />
  </StrictMode>,
);
