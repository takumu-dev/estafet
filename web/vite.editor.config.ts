import react from "@vitejs/plugin-react";
import { defineConfig } from "vite";

/** The page of the factory editor. Only the edit mode of the start command gives it to a browser. */
export default defineConfig({
  root: "editor",
  plugins: [react()],
  // "pnpm run dev:editor" shows the page with live changes, and takes the data from an editor that
  // runs.
  server: { host: "127.0.0.1", port: 5174, proxy: { "/graphql": "http://127.0.0.1:8081" } },
});
