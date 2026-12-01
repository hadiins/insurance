import { describe, expect, it } from "vitest";
import { money } from "./persian";

/**
 * AGENTS.md §1: money is Persian digits + «٬» grouping, and a negative is marked with an explicit
 * minus sign (U+2212) as well as colour — a debit must never look like a stray dash or a positive.
 *
 * These cases used to live in the Playwright spec behind `import("/src/lib/persian.ts")`, which only
 * exists while Vite's dev server is running. The formatting rule is not a browser behaviour, so it
 * belongs here; the browser spec only asserts what a user can actually see.
 */
describe("money", () => {
  it("groups thousands with Persian digits", () => {
    expect(money(1_234_567)).toBe("۱٬۲۳۴٬۵۶۷");
    expect(money(0)).toBe("۰");
    expect(money(999)).toBe("۹۹۹");
  });

  it("marks a negative with U+2212 in front of the Persian digits", () => {
    expect(money(-1_234_567)).toBe("−۱٬۲۳۴٬۵۶۷");
    expect(money(-5_000)).toBe("−۵٬۰۰۰");
    // A plain hyphen or a trailing minus would pass a loose "contains a dash" check, so pin the
    // code point the UI relies on.
    expect(money(-1).codePointAt(0)).toBe(0x2212);
  });

  it("rounds to whole Toman before formatting, never to a fractional or Latin-digit string", () => {
    expect(money(1_234.6)).toBe("۱٬۲۳۵");
    expect(money(-1_234.6)).toBe("−۱٬۲۳۵");
    expect(money(-0.4)).toBe("۰");
    expect(money(-1_234_567)).not.toMatch(/[0-9-]/);
  });
});
