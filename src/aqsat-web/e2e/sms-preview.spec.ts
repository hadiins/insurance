import { expect, test, type Page } from "@playwright/test";

/**
 * Manual reminders are preview-first: count and cost must be shown before anything can be sent,
 * and the cost must be the count times the per-message price. Never presses send, since the dev
 * stack talks to a real SMS panel.
 */
const PASSWORD = "Passw0rd!1";
const MANAGER = "09120000001";
const PER_MESSAGE_TOMAN = 115;

const rx = (s: string) =>
  new RegExp(`^${s.replace(/[.*+?^${}()|[\]\\]/g, "\\$&").replace(/~/g, "\u200c?")}$`);
const latin = (s: string) => Number(s.replace(/[۰-۹]/g, (d) => String("۰۱۲۳۴۵۶۷۸۹".indexOf(d))).replace(/٬/g, ""));

async function openReminders(page: Page) {
  await page.goto("/");
  await page.getByRole("textbox", { name: "شمارهٔ همراه" }).fill(MANAGER);
  await page.getByRole("textbox", { name: "رمز عبور" }).fill(PASSWORD);
  await page.getByRole("button", { name: "ورود به دفتر" }).click();
  await expect(page.getByRole("button", { name: "خروج", exact: true })).toBeVisible();
  await page
    .getByRole("combobox")
    .filter({ has: page.locator("option", { hasText: "نمایندگی ۴۰۰۱" }) })
    .selectOption({ label: "نمایندگی ۴۰۰۱" });

  const sidebar = page.getByRole("complementary");
  await sidebar.getByRole("textbox", { name: rx("جست~وجوی منو") }).fill("یادآوری");
  await sidebar.getByRole("button", { name: rx("زمان~بندی یادآوری") }).click();
  await expect(page.getByRole("heading", { name: /یادآوری\s*پیامکی/ })).toBeVisible();
}

test("preview shows count and cost before send is offered", async ({ page }) => {
  await openReminders(page);

  await expect(page.getByRole("button", { name: "تأیید و ارسال", exact: true })).toHaveCount(0);
  await page.getByRole("button", { name: rx("پیش~نمایش") }).click();

  const summary = page.getByText(/[۰-۹]+ پیامک — تقریباً [۰-۹٬]+ تومان/);
  await expect(summary).toBeVisible();
  const [, count, cost] = (await summary.innerText()).match(/([۰-۹]+) پیامک — تقریباً ([۰-۹٬]+) تومان/)!;
  expect(latin(count)).toBeGreaterThan(0);
  expect(latin(cost)).toBe(latin(count) * PER_MESSAGE_TOMAN);
  await expect(page.getByRole("button", { name: "تأیید و ارسال", exact: true })).toBeEnabled();
});

test("a filter with no recipients keeps send disabled", async ({ page }) => {
  await openReminders(page);

  await page.getByRole("combobox").filter({ has: page.locator("option", { hasText: "جزئی" }) }).selectOption("Partial");
  await page.getByRole("button", { name: rx("پیش~نمایش") }).click();

  await expect(page.getByText("۰ پیامک — تقریباً ۰ تومان")).toBeVisible();
  await expect(page.getByRole("button", { name: "تأیید و ارسال", exact: true })).toBeDisabled();
});
