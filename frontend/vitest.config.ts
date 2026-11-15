import { fileURLToPath, URL } from 'node:url';
import { defineConfig } from 'vitest/config';

export default defineConfig({
  resolve: { alias: { '@': fileURLToPath(new URL('./src', import.meta.url)) } },
  // The tests read no .env file: the .env.local written by CI (VITE_API_URL of production,
  // for the build) or a developer's would change the URLs they expect (/api/v1). src has none.
  envDir: fileURLToPath(new URL('./src', import.meta.url)),
  test: {
    environment: 'jsdom',
    include: ['src/**/*.test.{ts,tsx}'],
    restoreMocks: true,
    unstubGlobals: true,
  },
});
