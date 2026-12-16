import { defineConfig } from "@playwright/test";

/**
 * End-to-end smoke tests whose stack starts itself: `webServer` below boots the API against a
 * freshly seeded demo database and the Vite dev server, so `npm run e2e` is the only command needed.
 * Set CI=true to force both to start even if something already answers on the ports.
 *
 * The demo database has fixed logins (DevSeeder.DemoManagerMobile / DemoOwnerMobile), so these
 * specs stay valid across reseeds. `channel` defaults to the locally installed Edge because
 * `npx playwright install` is not part of the dev setup; set E2E_CHANNEL=chromium when the browser
 * bundle is installed (CI does), or E2E_BASE_URL to test an already-running stack and skip
 * `webServer` entirely.
 */
const API_URL = process.env.E2E_API_URL ?? "http://127.0.0.1:5027";
const WEB_URL = process.env.E2E_BASE_URL ?? "http://127.0.0.1:5173";

export default defineConfig({
  testDir: "./e2e",
  fullyParallel: false,
  workers: 1,
  timeout: 45_000,
  expect: { timeout: 10_000 },
  retries: 0,
  reporter: [["list"]],
  use: {
    baseURL: WEB_URL,
    channel: process.env.E2E_CHANNEL ?? "msedge",
    locale: "fa-IR",
    viewport: { width: 1440, height: 900 },
    trace: "retain-on-failure",
  },
  // A stack the caller already runs (E2E_BASE_URL) stays the caller's business — never start on top
  // of it. Otherwise both servers are ours: the API script reseeds AqsatUI first (scripts/e2e-api.*).
  webServer: process.env.E2E_BASE_URL
    ? undefined
    : [
        {
          command:
            process.platform === "win32"
              ? "powershell -NoProfile -ExecutionPolicy Bypass -File ../../scripts/e2e-api.ps1"
              : "bash ../../scripts/e2e-api.sh",
          url: `${API_URL}/health`,
          timeout: 300_000,
          reuseExistingServer: !process.env.CI,
        },
        {
          command: "npm run dev -- --host 127.0.0.1 --port 5173 --strictPort",
          url: WEB_URL,
          timeout: 120_000,
          reuseExistingServer: !process.env.CI,
        },
      ],
});
