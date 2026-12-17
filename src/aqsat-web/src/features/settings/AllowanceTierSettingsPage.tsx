import { useEffect, useState } from "react";
import { api, ApiError } from "../../lib/api";
import { fa } from "../../lib/persian";
import { isoToJalaliText, jalaliTextToIso, toJalaliDisplay, todayIsoLocal } from "../../lib/jalali";
import { EmptyState } from "../../components/EmptyState";
import { ErrorBanner } from "../../components/ErrorState";
import { ShieldIcon } from "@phosphor-icons/react";

interface AllowanceTierDto {
  id: string;
  minDaysOverdue: number;
  percent: number;
  effectiveFrom: string;
}

interface RungInput {
  days: string;
  percent: string;
}

const inputClass =
  "w-full rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[13.5px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30";

/** «ذخیرهٔ پله‌ای مطالبات مشکوک‌الوصول» — how a defaulted installment is provisioned
 * over time (e.g. 10% at 30 days, 30% at 60, 50% at 90, 100% at 120) instead of one
 * full write-off. Each version is dated like the VAT rate; the version in force when an
 * installment defaulted governs its whole life, so a later change never rewrites a closed
 * month. Until no version is configured nothing changes: the classic single 100% step. */
export function AllowanceTierSettingsPage() {
  const [tiers, setTiers] = useState<AllowanceTierDto[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  const [newEffectiveFrom, setNewEffectiveFrom] = useState(isoToJalaliText(todayIsoLocal()));
  const [rungs, setRungs] = useState<RungInput[]>([
    { days: "30", percent: "10" },
    { days: "60", percent: "30" },
    { days: "90", percent: "50" },
    { days: "120", percent: "100" },
  ]);

  function reload() {
    api
      .get<AllowanceTierDto[]>("/settings/allowance-tiers")
      .then(setTiers)
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در بارگذاری پله‌ها"));
  }

  useEffect(() => {
    reload();
  }, []);

  const versions = new Map<string, AllowanceTierDto[]>();
  for (const tier of tiers ?? [])
    versions.set(tier.effectiveFrom, [...(versions.get(tier.effectiveFrom) ?? []), tier]);

  function localProblem(): string | null {
    if (!jalaliTextToIso(newEffectiveFrom)) return "تاریخ شروع نسخهٔ جدید معتبر نیست.";
    const parsed = rungs.map((r) => ({ days: Number(r.days), percent: Number(r.percent) }));
    if (parsed.some((r) => !Number.isInteger(r.days) || r.days < 0)) return "تعداد روز هر پله باید عدد طبیعی باشد.";
    if (parsed.some((r) => !Number.isFinite(r.percent) || r.percent <= 0 || r.percent > 100))
      return "درصد هر پله باید بین ۱ تا ۱۰۰ باشد.";
    for (let i = 1; i < parsed.length; i++) {
      if (parsed[i].days <= parsed[i - 1].days) return "تعداد روز هر پله باید از پلهٔ قبلی بیشتر باشد.";
      if (parsed[i].percent <= parsed[i - 1].percent) return "درصد تجمعی باید صعودی باشد.";
    }
    if (parsed[parsed.length - 1]?.percent !== 100) return "پلهٔ آخر باید ۱۰۰٪ باشد.";
    return null;
  }

  async function saveVersion() {
    const iso = jalaliTextToIso(newEffectiveFrom);
    const problem = localProblem();
    if (!iso || problem) {
      setError(problem);
      return;
    }
    setError(null);
    try {
      await api.put("/settings/allowance-tiers", {
        effectiveFrom: iso,
        tiers: rungs.map((r) => ({ minDaysOverdue: Number(r.days), percent: Number(r.percent) })),
      });
      reload();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "ثبت پله‌ها ناموفق بود.");
    }
  }

  return (
    <div>
      <h2 className="mb-2 text-xl font-extrabold tracking-tight text-(--ice)">
        ذخیرهٔ <em className="font-extralight not-italic text-(--ice-2)">پله‌ای</em>
      </h2>
      <p className="mb-4.5 text-[12.5px] text-(--ice-3)">
        از چند روز پس از مهلت وصول، چه درصدی از مانده به‌عنوان ذخیره در سود و زیان هزینه شود. هر نسخه
        تاریخ‌دار است و قسطی که قبلاً نکول شده با نسخهٔ زمان خودش محاسبه می‌شود؛ تا نسخه‌ای ثبت نشود
        همان سوخت ۱۰۰٪ قبلی برقرار است.
      </p>

      <ErrorBanner message={error} className="mb-4.5 text-[12.5px]" />

      <div className="table-scroll overflow-x-auto rounded-(--r-lg) border border-(--edge) bg-(--pane)">
        {tiers !== null && tiers.length === 0 ? (
          <EmptyState
            icon={ShieldIcon}
            title="هنوز نسخه‌ای ثبت نشده است"
            description="تا نسخه‌ای ثبت نشود، کل ماندهٔ قسط نکول‌شده پس از مهلت نکول یک‌جا ذخیره می‌شود؛ اولین نسخه را از فرم پایین ثبت کنید."
          />
        ) : (
          <table className="w-full border-collapse">
            <thead>
              <tr>
                {["نسخه (از تاریخ)", "روز تأخیر", "درصد تجمعی ذخیره"].map((h) => (
                  <th
                    key={h}
                    className="border-b border-(--edge) px-3 py-2.5 text-right text-[10.5px] font-medium tracking-wider text-(--ice-3)"
                  >
                    {h}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {[...versions.entries()].map(([effectiveFrom, rows]) => (
                <tr key={effectiveFrom} className="border-t border-(--edge) first:border-t-0">
                  <td className="px-3 py-2.5 align-top text-[13.5px] font-semibold tabular-nums">
                    {toJalaliDisplay(effectiveFrom)}
                  </td>
                  <td className="px-3 py-2.5 align-top text-[13.5px] tabular-nums">
                    {rows.map((r) => (
                      <div key={r.id} className="whitespace-nowrap">+{fa(r.minDaysOverdue)} روز</div>
                    ))}
                  </td>
                  <td className="px-3 py-2.5 align-top text-[13.5px] font-bold tabular-nums text-(--mint)">
                    {rows.map((r) => (
                      <div key={r.id}>{fa(r.percent)}٪</div>
                    ))}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}

        <div className="border-t border-(--edge) p-3">
          <div className="mb-2 text-[12px] font-semibold text-(--ice-2)">نسخهٔ جدید</div>
          <div className="mb-2 flex items-end gap-2">
            <div className="w-36">
              <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">از تاریخ</label>
              <input
                value={newEffectiveFrom}
                onChange={(e) => setNewEffectiveFrom(e.target.value)}
                dir="ltr"
                className={inputClass}
              />
            </div>
            <button
              type="button"
              onClick={() => setRungs([...rungs, { days: "", percent: "" }])}
              className="rounded-(--r) border border-(--edge-2) bg-(--btn-bg) px-3 py-2 text-[12.5px] font-semibold text-(--ice-2) hover:bg-(--btn-hov)"
            >
              + پله
            </button>
          </div>

          {rungs.map((rung, index) => (
            <div key={index} className="mb-2 flex items-end gap-2">
              <div className="w-24">
                <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">روز تأخیر</label>
                <input
                  value={rung.days}
                  onChange={(e) =>
                    setRungs(rungs.map((r, i) => (i === index ? { ...r, days: e.target.value } : r)))
                  }
                  dir="ltr"
                  className={inputClass}
                />
              </div>
              <div className="w-24">
                <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">درصد تجمعی</label>
                <input
                  value={rung.percent}
                  onChange={(e) =>
                    setRungs(rungs.map((r, i) => (i === index ? { ...r, percent: e.target.value } : r)))
                  }
                  dir="ltr"
                  className={inputClass}
                />
              </div>
              {rungs.length > 1 && (
                <button
                  type="button"
                  onClick={() => setRungs(rungs.filter((_, i) => i !== index))}
                  className="mb-0.5 rounded-(--r) px-2 py-1 text-[12px] text-(--ember) hover:bg-(--btn-hov)"
                >
                  حذف
                </button>
              )}
            </div>
          ))}

          <button
            type="button"
            onClick={saveVersion}
            className="rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105"
          >
            ثبت نسخه
          </button>
        </div>
      </div>
    </div>
  );
}
