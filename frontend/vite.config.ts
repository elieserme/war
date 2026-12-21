import { fileURLToPath, URL } from 'node:url';
import tailwindcss from '@tailwindcss/vite';
import react from '@vitejs/plugin-react';
import { defineConfig } from 'vite';
import { iconWeights } from './vite-icon-weights';

// The API (../backend) serves on http://127.0.0.1:8080; API_TARGET proxies somewhere else.
// /api/* goes through Vite to the API (/api/v1/x → /v1/x), so there is no CORS in dev.
const API_TARGET = process.env.API_TARGET ?? 'http://127.0.0.1:8080';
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
  plugins: [react(), tailwindcss(), iconWeights(fileURLToPath(new URL('./src/components/icons.tsx', import.meta.url)))],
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
    chunkSizeWarningLimit: 1000,
    rollupOptions: {
      output: {
        // The libraries of every page in a chunk of their own: a deploy of the app does not
        // change it, so the browser keeps it in cache
        manualChunks(id) {
          if (/node_modules[\\/](react|react-dom|scheduler|react-router|@tanstack[\/]query-core|@tanstack[\/]react-query|react-intl|@formatjs)[\\/]/.test(id)) return 'vendor';
        },
      },
    },
  },
}));
