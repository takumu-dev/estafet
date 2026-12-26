import react from "@vitejs/plugin-react";
import { defineConfig } from "vite";

export default defineConfig({
  plugins: [react()],
  // "pnpm run dev" shows the page with live changes, and takes the data from a scheduler that runs.
  server: { host: "127.0.0.1", proxy: { "/graphql": "http://127.0.0.1:8080" } },
});
