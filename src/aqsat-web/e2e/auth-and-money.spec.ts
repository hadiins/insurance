import { expect, test, type Page } from "@playwright/test";

/**
 * Two things the browser walkthroughs kept proving by hand:
 *   1. the platform panel is permission-gated, so an agency manager must not see any owner screen
 *      and the platform owner must not see agency screens;
 *   2. money is rendered tabular (AGENTS.md §1), which is a CSS contract no unit test can see.
 *
 * Runs against the demo database seeded by scripts/reseed-ui-db.ps1 (fixed logins).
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

test("money formatting keeps Persian digits, separator and an explicit minus", async ({ page }) => {
  await login(page, MANAGER);

  // Import the real helper the pages use instead of scraping one table: the contract is
  // "Persian digits + thousands separator + explicit minus" (AGENTS.md §1), independent of which
  // worklist happens to have rows on this demo dataset.
  const formatted = await page.evaluate(async () => {
    const mod = (await import("/src/lib/persian.ts")) as { money: (n: number) => string };
    const td = document.createElement("td");
    document.body.appendChild(td);
    const variant = getComputedStyle(td).fontVariantNumeric;
    td.remove();
    return { positive: mod.money(1_234_567), negative: mod.money(-1_234_567), variant };
  });

  expect(formatted.positive).toBe("۱٬۲۳۴٬۵۶۷");
  expect(formatted.negative).toBe("−۱٬۲۳۴٬۵۶۷");
  expect(formatted.variant).toContain("tabular-nums");
});
