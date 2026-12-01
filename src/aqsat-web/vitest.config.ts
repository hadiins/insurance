import { defineConfig } from "vitest/config";

/**
 * Unit tests only: `e2e/*.spec.ts` belongs to Playwright, which needs its own stack (see
 * playwright.config.ts). Without this include, `vitest run` collects the specs too and fails on
 * Playwright's `test` import.
 */
export default defineConfig({
  test: {
    include: ["src/**/*.test.{ts,tsx}"],
    environment: "node",
  },
});
