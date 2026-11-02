import { defineConfig, devices } from '@playwright/test';

/**
 * End-to-end tests against a running API (06 §12): `npm run dev` with the API on :8080 (or
 * API_TARGET), and a company of `seed-demo` for the signin (E2E_EMAIL, E2E_PASSWORD).
 */
export default defineConfig({
  testDir: 'e2e',
  timeout: 60_000,
  // The tests run in parallel against one API in dev: its answers can take a few seconds
  expect: { timeout: 10_000 },
  fullyParallel: false,
  reporter: [['list']],
  use: {
    baseURL: process.env.E2E_BASE_URL ?? 'http://localhost:5174',
    locale: 'pt-BR',
    timezoneId: 'America/Sao_Paulo',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
  },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'] } }],
  webServer: process.env.E2E_BASE_URL
    ? undefined
    : { command: 'npm run dev', url: 'http://localhost:5174', reuseExistingServer: true, timeout: 120_000 },
});
