import { useMemo, useState } from "react";
import { fa, money } from "../../lib/persian";
import {
  isoToJalaliParts,
  jalaaliMonthLength,
  jalaliFirstWeekdayOffset,
  jalaliPartsToIso,
  todayJalaliParts,
} from "../../lib/jalali";

const MONTHS = ["فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور", "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند"];
const WEEKDAYS = ["ش", "ی", "د", "س", "چ", "پ", "ج"];

export interface CalendarCheque {
  id: string;
  source: string;
  amount: number;
  dueDate: string | null;
  status: string;
  customerName: string;
}

/** Month view of cheque due dates in the Jalali calendar: each day shows how many cheques fall due
 * and their total, so the agent can see heavy days ahead. Clicking a day filters the list below. */
export function ChequeCalendar<T extends CalendarCheque>({
  rows,
  selectedIso,
  onSelect,
}: {
  rows: T[];
  selectedIso: string | null;
  onSelect: (iso: string | null) => void;
}) {
  const today = todayJalaliParts();
  const [view, setView] = useState({ jy: today.jy, jm: today.jm });

  const byDay = useMemo(() => {
    const map = new Map<number, { count: number; total: number; bounced: number }>();
    for (const r of rows) {
      const p = isoToJalaliParts(r.dueDate);
      if (!p || p.jy !== view.jy || p.jm !== view.jm) continue;
      const cur = map.get(p.jd) ?? { count: 0, total: 0, bounced: 0 };
      cur.count++;
      cur.total += r.amount;
      if (r.status === "Bounced") cur.bounced++;
      map.set(p.jd, cur);
    }
    return map;
  }, [rows, view]);

  const days = jalaaliMonthLength(view.jy, view.jm);
  const offset = jalaliFirstWeekdayOffset(view.jy, view.jm);
  const monthTotal = [...byDay.values()].reduce((s, d) => s + d.total, 0);

  function shift(delta: number) {
    setView((v) => {
      let jm = v.jm + delta;
      let jy = v.jy;
      if (jm < 1) { jm = 12; jy--; }
      if (jm > 12) { jm = 1; jy++; }
      return { jy, jm };
    });
  }

  return (
    <div className="mb-4.5 rounded-(--r-lg) border border-(--edge) bg-(--pane) p-4">
      <div className="mb-3 flex items-center justify-between">
        <button type="button" onClick={() => shift(-1)} className="rounded-(--r) px-2 py-1 text-(--ice-3) hover:bg-(--hov)">
          ›
        </button>
        <div className="text-[13px] font-bold text-(--ice)">
          {MONTHS[view.jm - 1]} {fa(view.jy)}
          <span className="ms-2 text-[11.5px] font-normal text-(--ice-3)">جمع ماه: {money(monthTotal)}</span>
        </div>
        <button type="button" onClick={() => shift(1)} className="rounded-(--r) px-2 py-1 text-(--ice-3) hover:bg-(--hov)">
          ‹
        </button>
      </div>
      <div className="grid grid-cols-7 gap-1 text-center">
        {WEEKDAYS.map((w) => (
          <div key={w} className="text-[11px] text-(--ice-3)">{w}</div>
        ))}
        {Array.from({ length: offset }, (_, i) => <div key={`e${i}`} />)}
        {Array.from({ length: days }, (_, i) => {
          const jd = i + 1;
          const iso = jalaliPartsToIso(view.jy, view.jm, jd);
          const d = byDay.get(jd);
          const isToday = view.jy === today.jy && view.jm === today.jm && jd === today.jd;
          const selected = selectedIso === iso;
          return (
            <button
              key={jd}
              type="button"
              disabled={!d}
              onClick={() => onSelect(selected ? null : iso)}
              className={`min-h-14 rounded-(--r) border p-1 text-[11px] transition-colors ${
                selected ? "border-(--mint) bg-(--mint)/15" : isToday ? "border-(--edge-2)" : "border-transparent"
              } ${d ? "hover:bg-(--hov)" : "opacity-50"}`}
            >
              <div className="font-semibold text-(--ice-2)">{fa(jd)}</div>
              {d && (
                <>
                  <div className={d.bounced ? "text-(--ember)" : "text-(--mint)"}>{fa(d.count)} چک</div>
                  <div className="text-[10px] text-(--ice-3)">{money(d.total)}</div>
                </>
              )}
            </button>
          );
        })}
      </div>
    </div>
  );
}
