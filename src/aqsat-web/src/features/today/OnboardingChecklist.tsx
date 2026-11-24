import { useEffect, useState } from "react";
import { api } from "../../lib/api";
import { fa } from "../../lib/persian";

interface Step {
  key: string;
  label: string;
  done: boolean;
}

const DISMISS_KEY = "aqsat.onboarding.dismissed";

/** چک‌لیست راه‌اندازی — derived entirely from data the agency already has (no new table): agency
 * code, danger-zone manager mobile, at least one marketer, at least one policy. A step whose read
 * fails (e.g. missing permission) is left out rather than shown as undone. Hides itself once every
 * step is done, or when the user dismisses it (remembered per browser). */
export function OnboardingChecklist() {
  const [steps, setSteps] = useState<Step[] | null>(null);
  const [dismissed, setDismissed] = useState(() => localStorage.getItem(DISMISS_KEY) === "1");

  useEffect(() => {
    if (dismissed) return;
    let cancelled = false;
    (async () => {
      const [settings, marketers, policies] = await Promise.all([
        api.get<{ agencyCode: string | null; dangerZoneManagerMobile: string | null }>("/settings/agency").catch(() => null),
        api.get<unknown[]>("/marketers").catch(() => null),
        api.get<unknown[]>("/policies").catch(() => null),
      ]);
      if (cancelled) return;
      const list: Step[] = [];
      if (settings) {
        list.push({ key: "code", label: "کد نمایندگی را در تنظیمات نمایندگی ثبت کنید", done: Boolean(settings.agencyCode) });
        list.push({ key: "mobile", label: "موبایل مدیر را برای تأییدهای حساس ثبت کنید", done: Boolean(settings.dangerZoneManagerMobile) });
      }
      if (marketers) list.push({ key: "marketer", label: "اولین بازاریاب را تعریف کنید", done: marketers.length > 0 });
      if (policies) list.push({ key: "policy", label: "اولین بیمه‌نامه را صادر یا ایمپورت کنید", done: policies.length > 0 });
      setSteps(list);
    })();
    return () => {
      cancelled = true;
    };
  }, [dismissed]);

  if (dismissed || !steps || steps.length === 0 || steps.every((s) => s.done)) return null;
  const doneCount = steps.filter((s) => s.done).length;

  return (
    <div className="mb-4.5 rounded-(--r-lg) border border-(--mint)/40 bg-(--mint)/5 p-4">
      <div className="mb-2 flex items-center justify-between">
        <div className="text-[13px] font-bold text-(--ice)">
          راه‌اندازی نمایندگی
          <span className="ms-2 text-[11.5px] font-normal text-(--ice-3)">
            {fa(doneCount)} از {fa(steps.length)} انجام شده
          </span>
        </div>
        <button
          type="button"
          onClick={() => {
            localStorage.setItem(DISMISS_KEY, "1");
            setDismissed(true);
          }}
          className="text-[11.5px] text-(--ice-3) underline underline-offset-2 hover:text-(--ice)"
        >
          بستن
        </button>
      </div>
      <ul className="space-y-1">
        {steps.map((s) => (
          <li key={s.key} className={`text-[12.5px] ${s.done ? "text-(--ice-3) line-through" : "text-(--ice-2)"}`}>
            {s.done ? "✓" : "○"} {s.label}
          </li>
        ))}
      </ul>
    </div>
  );
}
