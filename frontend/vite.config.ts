import { fileURLToPath, URL } from 'node:url';
import tailwindcss from '@tailwindcss/vite';
import react from '@vitejs/plugin-react';
import { defineConfig } from 'vite';

// The API (../api) serves on http://localhost:8080; API_TARGET proxies somewhere else.
// /api/* goes through Vite to the API (/api/v1/x → /v1/x), so there is no CORS in dev.
const API_TARGET = process.env.API_TARGET ?? 'http://localhost:8080';
const proxy = {
  '/api': {
    target: API_TARGET,
    changeOrigin: true,
    secure: false,
    rewrite: (path: string) => path.replace(/^\/api/, ''),
  },
};

// The port of WEB_URL in the API (the links of the e-mails); the admin panel uses 5173
const PORT = 5174;

export default defineConfig(({ mode }) => ({
  plugins: [react(), tailwindcss()],
  base: process.env.VITE_BASE_URL || '/',
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
    },
  },
  server: { host: true, port: PORT, strictPort: true, proxy },
  preview: { host: true, port: PORT, strictPort: true, proxy },
  build: {
    sourcemap: mode === 'development',
    chunkSizeWarningLimit: 3000,
  },
}));
