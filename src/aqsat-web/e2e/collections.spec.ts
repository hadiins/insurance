import { expect, test, type Page } from "@playwright/test";

/**
 * The early-warning loop end to end: the seeded `UI-DUE-01` installment sits inside its 3-day
 * settlement window, so it must show on the Today countdown; recording its receipt must take it
 * off. Serial because the second test mutates what the first reads and the third checks.
 */
const PASSWORD = "Passw0rd!1";
const MANAGER = "09120000001";
const POLICY = "UI-DUE-01";
const AMOUNT = "۶۰۰٬۰۰۰";

const rx = (s: string) =>
  new RegExp(`^${s.replace(/[.*+?^${}()|[\]\\]/g, "\\$&").replace(/~/g, "\u200c?")}$`);

async function loginToAgencyA(page: Page) {
  await page.goto("/");
  await page.getByRole("textbox", { name: "شمارهٔ همراه" }).fill(MANAGER);
  await page.getByRole("textbox", { name: "رمز عبور" }).fill(PASSWORD);
  await page.getByRole("button", { name: "ورود به دفتر" }).click();
  await expect(page.getByRole("button", { name: "خروج", exact: true })).toBeVisible();
  await page
    .getByRole("combobox")
    .filter({ has: page.locator("option", { hasText: "نمایندگی ۴۰۰۱" }) })
    .selectOption({ label: "نمایندگی ۴۰۰۱" });
}

async function openFromMenu(page: Page, title: string) {
  const sidebar = page.getByRole("complementary");
  await sidebar.getByRole("textbox", { name: rx("جست~وجوی منو") }).fill(title.replace(/~/g, "\u200c"));
  await sidebar.getByRole("button", { name: rx(title) }).click();
}

function countdownPanel(page: Page) {
  return page
    .locator("section")
    .filter({ has: page.getByRole("heading", { name: rx("شمارش~معکوس تسویه") }) });
}

test.describe.serial("settlement countdown and receipt", () => {
  test("an installment inside its window is on the countdown", async ({ page }) => {
    await loginToAgencyA(page);
    await openFromMenu(page, "امروز");

    const panel = countdownPanel(page);
    await expect(panel).toBeVisible({ timeout: 30_000 });
    const row = panel.getByRole("button").filter({ hasText: AMOUNT });
    await expect(row).toBeVisible();
    await expect(row).toContainText("قسط ۱");
    await expect(row).toContainText(/[۰-۹]+ روز مانده|سررسید مهلت/);
    await expect(panel).toContainText("۱ قسط");

    const amount = row.locator("span").filter({ hasText: rx(AMOUNT) }).first();
    expect(await amount.evaluate((el) => getComputedStyle(el).fontVariantNumeric)).toContain("tabular-nums");
  });

  test("recording the full receipt settles the installment", async ({ page }) => {
    await loginToAgencyA(page);
    await openFromMenu(page, "ثبت دریافتی~ها");

    await page.getByPlaceholder(/شمارهٔ بیمه\u200c?نامه/).fill(POLICY);
    await page.getByRole("button", { name: "جستجو", exact: true }).click();
    await page.locator("td").filter({ hasText: POLICY, visible: true }).first().click();

    await page.getByRole("button", { name: "ثبت دریافت", exact: true }).click();
    const dialog = page.getByRole("dialog");
    await expect(dialog.getByRole("textbox").first()).toHaveValue(AMOUNT);
    const cashBox = dialog.getByRole("combobox").filter({ has: page.locator("option", { hasText: /آزمایشی/ }) });
    await expect(cashBox).not.toHaveValue("");
    await dialog.getByRole("button", { name: "ثبت پرداخت", exact: true }).click();

    await expect(dialog).toHaveCount(0);
    await expect(page.getByText(`${POLICY} — مشتری مهلت تسویه`)).toBeVisible();
    await expect(page.getByRole("button", { name: "ثبت دریافت", exact: true })).toHaveCount(0);
  });

  test("a settled installment leaves the countdown", async ({ page }) => {
    await loginToAgencyA(page);
    await openFromMenu(page, "امروز");

    const panel = countdownPanel(page);
    await expect(panel).toBeVisible({ timeout: 30_000 });
    await expect(panel).toContainText("هیچ قسطی در پنجرهٔ فعال تسویه نیست.");
    await expect(panel.getByRole("button").filter({ hasText: AMOUNT })).toHaveCount(0);
  });
});
