import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

const API_TARGET = "https://localhost:8443";

// The Quarkus API runs on https://localhost:8443 (self-signed certificate).
// In development every request to /api/* is proxied by Vite to the API, which
// avoids browser CORS checks and certificate warnings.
const proxy = {
  "/api": {
    target: API_TARGET,
    changeOrigin: true,
    secure: false,
    rewrite: (path: string) => path.replace(/^\/api/, ""),
  },
};

// https://vitejs.dev/config/
export default defineConfig(({ mode }) => ({
  plugins: [react()],
  server: {
    host: true,
    port: 5173,
    proxy,
  },
  preview: {
    host: true,
    port: 5173,
    proxy,
  },
  build: {
    sourcemap: mode === "development",
  },
  base: "./",
}));
