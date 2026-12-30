import react from "@vitejs/plugin-react";
import { defineConfig } from "vite";

export default defineConfig({
  plugins: [react()],
  // "pnpm run dev" shows the page with live changes, and takes the data from a scheduler that runs.
  server: {
    host: "127.0.0.1",
    // The programs refuse the requests of other web sites, so they must see the address of this page.
    proxy: {
      "/graphql": { target: "http://127.0.0.1:8080", changeOrigin: false },
      "/problems": { target: "http://127.0.0.1:8080", changeOrigin: false },
    },
  },
});
