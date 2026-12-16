import { expect, test, type Page } from "@playwright/test";

/**
 * Two things the browser walkthroughs kept proving by hand:
 *   1. the platform panel is permission-gated, so an agency manager must not see any owner screen
 *      and the platform owner must not see agency screens;
 *   2. money is rendered tabular (AGENTS.md §1), which is a CSS contract no unit test can see.
 *
 * The stack is started by playwright.config.ts (fresh demo database, API, Vite) and the logins are
 * fixed by the demo fixture.
 */
const PASSWORD = "Passw0rd!1";
const MANAGER = "09120000001";
const OWNER = "09120000002";

const PLATFORM_NAV = ["مدیریت نقش‌ها", "پایش سامانه", "به‌روزرسانی سیستم"];

async function login(page: Page, mobile: string) {
  await page.goto("/");
  await page.getByRole("textbox", { name: "شمارهٔ همراه" }).fill(mobile);
  await page.getByRole("textbox", { name: "رمز عبور" }).fill(PASSWORD);
  await page.getByRole("button", { name: "ورود به دفتر" }).click();

  // The header logout button only renders after /api/auth/me succeeds. exact:true avoids matching
  // the "خروجی اکسل" (Excel export) button on screens that have one.
  await expect(page.getByRole("button", { name: "خروج", exact: true })).toBeVisible();
}

async function logout(page: Page) {
  await page.getByRole("button", { name: "خروج", exact: true }).click();
  await expect(page.getByRole("button", { name: "ورود به دفتر" })).toBeVisible();
}

test("agency manager never sees the platform panel", async ({ page }) => {
  await login(page, MANAGER);

  const sidebar = page.getByRole("complementary");
  await expect(sidebar.getByRole("button", { name: "فهرست اقساط", exact: true })).toBeVisible();
  for (const label of PLATFORM_NAV) {
    await expect(sidebar.getByRole("button", { name: label, exact: true })).toHaveCount(0);
  }
});

test("platform owner sees only platform screens", async ({ page }) => {
  await login(page, MANAGER);
  await logout(page);
  await login(page, OWNER);

  const sidebar = page.getByRole("complementary");
  for (const label of PLATFORM_NAV) {
    await expect(sidebar.getByRole("button", { name: label, exact: true })).toBeVisible();
  }
  await expect(sidebar.getByRole("button", { name: "فهرست اقساط", exact: true })).toHaveCount(0);
});

test("money cells keep Persian digits, a thousands separator and tabular alignment", async ({ page }) => {
  await login(page, MANAGER);

  // The demo policies live in the first agency; the dual-agency manager opens on the second.
  await page
    .getByRole("combobox")
    .filter({ has: page.locator("option", { hasText: "نمایندگی ۴۰۰۱" }) })
    .selectOption({ label: "نمایندگی ۴۰۰۱" });

  // The policy list is the smallest screen the demo fixture always fills (two customers, four
  // policies), so it is the reliable place to see real money columns. Reading the rendered cell
  // — not importing src/lib/persian.ts — keeps this spec valid against a built bundle too.
  // Sidebar groups start collapsed; the menu search opens every group that matches, so this is the
  // same path an operator takes rather than forcing a hidden element to be clicked.
  const sidebar = page.getByRole("complementary");
  await sidebar.getByRole("textbox", { name: "جست‌وجوی منو" }).fill("فهرست بیمه‌نامه‌ها");
  await sidebar.getByRole("button", { name: "فهرست بیمه‌نامه‌ها", exact: true }).click();
  await expect(page.getByRole("heading", { name: "فهرست بیمه‌نامه‌ها" })).toBeVisible();

  // Tabs stay mounted when another is active, so match only the rendered table.
  const cell = page
    .locator("td")
    .filter({ hasText: /[۰-۹]+٬[۰-۹]{3}/, visible: true })
    .first();
  await expect(cell).toBeVisible();

  // Display rule: Persian digits with «٬» grouping (AGENTS.md §1).
  await expect(cell).toContainText(/[۰-۹]+٬[۰-۹]{3}/);
  // Alignment rule: the numeric style is inherited rather than re-declared per page.
  expect(await cell.evaluate((el) => getComputedStyle(el).fontVariantNumeric)).toContain("tabular-nums");
});
