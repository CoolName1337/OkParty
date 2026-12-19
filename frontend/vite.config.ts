import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

const api = process.env.OKPARTY_API_TARGET ?? "http://localhost:5000";

export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    proxy: {
      "/api": { target: api, changeOrigin: true },
      "/hubs": { target: api, changeOrigin: true, ws: true }
    }
  }
});