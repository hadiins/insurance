import { expect, test, type Page } from "@playwright/test";

/**
 * Cancelling an unpaid policy must show the elapsed-coverage debt before the operator confirms,
 * then record that same amount as an open customer receivable in the customer file.
 *
 * The stack is started by playwright.config.ts (fresh demo database, API, Vite); the spec mutates
 * the seeded `UI-OLDER-01` policy, so it expects a fresh demo seed like the other E2E specs.
 */
const PASSWORD = "Passw0rd!1";
const MANAGER = "09120000001";
const POLICY = /UI-OLDER/;
const CUSTOMER = "مشتری آزمون رابط";

async function login(page: Page) {
  await page.goto("/");
  await page.getByRole("textbox", { name: "شمارهٔ همراه" }).fill(MANAGER);
  await page.getByRole("textbox", { name: "رمز عبور" }).fill(PASSWORD);
  await page.getByRole("button", { name: "ورود به دفتر" }).click();
  await expect(page.getByRole("button", { name: "خروج", exact: true })).toBeVisible();
}

test("cancelling an unpaid policy records an open customer receivable", async ({ page }) => {
  await login(page);

  // The dual-agency manager opens on the second agency by default; the demo policies live in the first.
  await page
    .getByRole("combobox")
    .filter({ has: page.locator("option", { hasText: "نمایندگی ۴۰۰۱" }) })
    .selectOption({ label: "نمایندگی ۴۰۰۱" });

  const sidebar = page.getByRole("complementary");
  await sidebar.getByRole("textbox", { name: "جست‌وجوی منو" }).fill("فهرست بیمه‌نامه‌ها");
  await sidebar.getByRole("button", { name: "فهرست بیمه‌نامه‌ها", exact: true }).click();
  await expect(page.getByRole("heading", { name: "فهرست بیمه‌نامه‌ها" })).toBeVisible();

  // Tabs stay mounted when another is active, so click only the rendered table row.
  await page.locator("td").filter({ hasText: POLICY, visible: true }).first().click();

  const cancelButton = page.getByRole("button", { name: "ابطال بیمه‌نامه", exact: true });
  await expect(cancelButton).toBeVisible();
  await cancelButton.click();

  const dialog = page.getByRole("dialog");
  const debtLine = dialog.locator("div").filter({ hasText: /^بدهی مشتری پس از ابطال:/ });
  await expect(debtLine).toBeVisible();
  expect(await page.locator("html").getAttribute("dir")).toBe("rtl");
  expect(await debtLine.evaluate((el) => getComputedStyle(el).fontVariantNumeric)).toContain("tabular-nums");
  const debtText = await debtLine.innerText();
  const debtAmount = debtText.match(/[۰-۹]+(?:٬[۰-۹]{3})*/)?.[0];
  expect(debtAmount).toBeTruthy();
  expect(debtAmount).not.toBe("۰");

  await dialog.locator("textarea").fill("انصراف مشتری پیش از پرداخت");
  await dialog.getByRole("button", { name: "ابطال بیمه‌نامه", exact: true }).click();

  await expect(page.getByText("بیمه‌نامه ابطال شد.")).toBeVisible();

  await page.getByRole("button", { name: CUSTOMER, exact: true }).click();
  await page.getByRole("button", { name: /^مطالبات/ }).click();

  const receivableRow = page.getByRole("row").filter({ hasText: POLICY, visible: true });
  await expect(receivableRow).toContainText("باز");
  await expect(receivableRow).toContainText(debtAmount!);
  const amountCell = receivableRow.locator("td").nth(2);
  expect(await amountCell.evaluate((el) => getComputedStyle(el).fontVariantNumeric)).toContain("tabular-nums");
});
