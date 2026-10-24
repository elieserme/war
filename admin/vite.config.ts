import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

// `quarkus dev` serves the API on http://localhost:8080; set API_TARGET to
// proxy somewhere else. Every request to /api/* goes through Vite to the API,
// which avoids browser CORS checks.
const API_TARGET = process.env.API_TARGET ?? "http://localhost:8080";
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
  // Served from the root of the Cloudflare Pages domain, so assets must be
  // referenced absolutely. A relative base (".") breaks deep links such as
  // /login or /color, where "./assets/..." resolves to /<route>/assets/...".
  base: "/",
}));
