import { toJalaali, toGregorian, isValidJalaaliDate, jalaaliMonthLength } from "jalaali-js";
import { fa, toLatinDigits } from "./persian";

export { jalaaliMonthLength };

/** CLAUDE.md — "Jalali dates displayed; store DateTimeOffset UTC." One conversion point for the
 * whole frontend, per docs/TASK-25-IDENTITY-VEHICLE.md §6.1's "یک نقطهٔ تبدیل مرکزی در هر لایه." */

export function isoToJalaliParts(iso: string | null | undefined): { jy: number; jm: number; jd: number } | null {
  if (!iso) return null;
  const m = iso.slice(0, 10).match(/^(\d{4})-(\d{2})-(\d{2})$/);
  if (!m) return null;
  const [, gy, gm, gd] = m;
  try {
    return toJalaali(Number(gy), Number(gm), Number(gd));
  } catch {
    return null;
  }
}

/** Raw Latin-digit "1405/05/23" — used as the JalaliDateField's internal editing text. */
export function isoToJalaliText(iso: string | null | undefined): string {
  if (!iso) return "";
  const parts = isoToJalaliParts(iso);
  if (!parts) return "";
  return `${parts.jy}/${String(parts.jm).padStart(2, "0")}/${String(parts.jd).padStart(2, "0")}`;
}

/** Persian-digit "۱۴۰۵/۰۵/۲۳" for read-only display (tables, file pages, reports). */
export function toJalaliDisplay(iso: string | null | undefined): string {
  const text = isoToJalaliText(iso);
  return text ? fa(text) : "—";
}

/** Persian-digit "۱۴۰۵/۰۵/۲۳ ۱۴:۰۵" for a full timestamp (audit log, timeline entries) — local time,
 * same as the Date-based formatting this replaces. */
export function toJalaliDateTimeDisplay(iso: string | null | undefined): string {
  if (!iso) return "—";
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return "—";
  const datePart = isoToJalaliText(`${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`);
  if (!datePart) return "—";
  const timePart = `${d.getHours().toString().padStart(2, "0")}:${d.getMinutes().toString().padStart(2, "0")}`;
  return fa(`${datePart} ${timePart}`);
}

export function todayJalaliParts(): { jy: number; jm: number; jd: number } {
  const now = new Date();
  return toJalaali(now.getFullYear(), now.getMonth() + 1, now.getDate());
}

/** Persian-digit Jalali date (no time) of an absolute UTC timestamp, in the viewer's local civil
 * day — for date-only columns fed by a DateTimeOffset (e.g. first-reminder-at). Slicing the ISO
 * string shows the UTC day, which is the previous day in Tehran for evening events. */
export function utcTimestampToJalaliDisplay(iso: string | null | undefined): string {
  if (!iso) return "—";
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return "—";
  return toJalaliDisplay(
    `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`,
  );
}

/** Local civil "HH:mm" of an absolute UTC timestamp — the presence chip's «تا ۱۴:۰۵». Slicing the
 * ISO string shows the UTC wall clock, 3:30 behind Tehran. */
export function localTimeDisplay(iso: string | null | undefined): string {
  if (!iso) return "—";
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return "—";
  return fa(`${d.getHours().toString().padStart(2, "0")}:${d.getMinutes().toString().padStart(2, "0")}`);
}

/** Today's **local** civil date as ISO "YYYY-MM-DD" — for every business date default and every
 * "today" filter. `new Date().toISOString().slice(0, 10)` is the UTC day, which is still YESTERDAY
 * in Tehran between 00:00 and 03:30: a receipt recorded then would be dated a day early and move
 * the settlement deadline (and the payment idempotency key) with it. */
export function todayIsoLocal(): string {
  const now = new Date();
  return `${now.getFullYear().toString().padStart(4, "0")}-${String(now.getMonth() + 1).padStart(2, "0")}-${String(now.getDate()).padStart(2, "0")}`;
}

/** First day of the current **local** civil month as ISO "YYYY-MM-DD" — the P&L "this month"
 * range start. Constructing a local-midnight Date and calling toISOString() shifts the day back
 * for any UTC-positive zone (Tehran): the same UTC-day trap todayIsoLocal exists for. */
export function monthStartIsoLocal(): string {
  const now = new Date();
  return `${now.getFullYear().toString().padStart(4, "0")}-${String(now.getMonth() + 1).padStart(2, "0")}-01`;
}

/** `days` days before the local today, same ISO "YYYY-MM-DD" shape — the "last 30 days" report
 * defaults must move off the local day too, not off the UTC one. */
export function isoLocalDaysAgo(days: number): string {
  return addDaysIsoLocal(-days);
}

/** Shifts a local or given ISO "YYYY-MM-DD" civil date by `deltaDays` without ever going through
 * UTC `toISOString()` (which drifts by a day in Tehran around midnight or across DST). */
export function addDaysIsoLocal(deltaDays: number, baseIso?: string): string {
  let d: Date;
  if (baseIso) {
    const m = baseIso.match(/^(\d{4})-(\d{2})-(\d{2})$/);
    d = m ? new Date(Number(m[1]), Number(m[2]) - 1, Number(m[3])) : new Date();
  } else {
    d = new Date();
  }
  d.setDate(d.getDate() + deltaDays);
  return `${d.getFullYear().toString().padStart(4, "0")}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`;
}

const JALALI_MONTHS = [
  "فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور",
  "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند",
];

/** Persian-digit "۲۴ شهریور ۱۴۰۵" — today's Jalali date for the shell header and login page. */
export function todayJalaliLongDisplay(): string {
  const { jy, jm, jd } = todayJalaliParts();
  return `${fa(jd)} ${JALALI_MONTHS[jm - 1]} ${fa(jy)}`;
}

export function jalaliPartsToIso(jy: number, jm: number, jd: number): string {
  const { gy, gm, gd } = toGregorian(jy, jm, jd);
  return `${gy.toString().padStart(4, "0")}-${String(gm).padStart(2, "0")}-${String(gd).padStart(2, "0")}`;
}

/** Iranian third-party motor policies always run a full Jalali year — same Jalali month/day, one
 * Jalali year later, clamped for the rare Esfand-30-in-a-leap-year case (mirrors the backend's own
 * AddPersianMonths clamp in Aqsat.Application/Schedule/DueDateCalculator.cs). */
export function addOneJalaliYear(iso: string): string | null {
  const parts = isoToJalaliParts(iso);
  if (!parts) return null;

  const targetYear = parts.jy + 1;
  const maxDay = jalaaliMonthLength(targetYear, parts.jm);
  const day = Math.min(parts.jd, maxDay);
  return jalaliPartsToIso(targetYear, parts.jm, day);
}

/** 0-6, Saturday-first (the Jalali week's own start day), for laying out a calendar grid. */
export function jalaliFirstWeekdayOffset(jy: number, jm: number): number {
  const { gy, gm, gd } = toGregorian(jy, jm, 1);
  const jsDay = new Date(gy, gm - 1, gd).getDay(); // 0 = Sunday … 6 = Saturday
  return (jsDay + 1) % 7; // 0 = Saturday … 6 = Friday
}

/** "1405/05/23" (Persian or Latin digits, "/" or "-" separator) -> ISO "2026-08-14", or null if
 * not a real Jalali date yet (still mid-typing, or genuinely invalid). */
export function jalaliTextToIso(input: string): string | null {
  const normalized = toLatinDigits(input).trim();
  const m = normalized.match(/^(\d{3,4})[/-](\d{1,2})[/-](\d{1,2})$/);
  if (!m) return null;

  const jy = Number(m[1]);
  const jm = Number(m[2]);
  const jd = Number(m[3]);
  if (!isValidJalaaliDate(jy, jm, jd)) return null;

  const { gy, gm, gd } = toGregorian(jy, jm, jd);
  return `${gy.toString().padStart(4, "0")}-${String(gm).padStart(2, "0")}-${String(gd).padStart(2, "0")}`;
}
