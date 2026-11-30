import { defineConfig } from "@playwright/test";

/**
 * End-to-end smoke tests against a running dev stack:
 *   API  http://127.0.0.1:5027   (scripts/reseed-ui-db.ps1)
 *   Web  http://127.0.0.1:5173   (npm run dev)
 *
 * The demo database has fixed logins (DevSeeder.DemoManagerMobile / DemoOwnerMobile), so these
 * specs stay valid across reseeds. `channel` defaults to the locally installed Edge because
 * `npx playwright install` is not part of the dev setup; set E2E_CHANNEL=chromium when the browser
 * bundle is installed, or E2E_BASE_URL to point at another origin.
 */
export default defineConfig({
  testDir: "./e2e",
  fullyParallel: false,
  timeout: 45_000,
  expect: { timeout: 10_000 },
  retries: 0,
  reporter: [["list"]],
  use: {
    baseURL: process.env.E2E_BASE_URL ?? "http://127.0.0.1:5173",
    channel: process.env.E2E_CHANNEL ?? "msedge",
    locale: "fa-IR",
    viewport: { width: 1440, height: 900 },
    trace: "retain-on-failure",
  },
});
