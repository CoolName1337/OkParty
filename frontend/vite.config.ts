import path from "node:path";
import { defineConfig, loadEnv } from "vite";
import react from "@vitejs/plugin-react";

export default defineConfig(({ mode }) => {
  // Keep local secrets in the repository-root .env file, shared with the API.
  const env = loadEnv(mode, path.resolve(process.cwd(), ".."), "");
  const api = env.OKPARTY_API_TARGET ?? "http://localhost:5000";

  return {
    plugins: [react()],
    server: {
      host: "0.0.0.0",
      port: 5173,
      proxy: {
        "/api": { target: api, changeOrigin: false },
        "/hubs": { target: api, changeOrigin: true, ws: true }
      }
    }
  };
});
