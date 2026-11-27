import { useEffect, useState } from "react";
import { api, ApiError } from "../../lib/api";
import { money } from "../../lib/persian";
import { toJalaliDisplay } from "../../lib/jalali";
import { Td, Th, Tr } from "../../components/Table";

interface KpiMarketerRow {
  marketerId: string | null;
  name: string;
  policyCount: number;
  totalReceivable: number;
}

interface KpiDashboardDto {
  from: string;
  to: string;
  dueInPeriod: number;
  collectedOfDue: number;
  collectionRatePercent: number | null;
  overdueOpen: number;
  overdueInstallmentCount: number;
  renewalsConverted: number;
  renewalsLost: number;
  renewalRatePercent: number | null;
  policiesIssued: number;
  salesTotal: number;
  marketers: KpiMarketerRow[];
}

function Card({ label, value, hint }: { label: string; value: string; hint?: string }) {
  return (
    <div className="rounded-(--r) border border-(--edge-2) p-4">
      <div className="text-[12px] text-(--ice-3)">{label}</div>
      <div className="mt-1 text-[20px] font-bold text-(--ice)">{value}</div>
      {hint && <div className="mt-1 text-[11.5px] text-(--ice-3)">{hint}</div>}
    </div>
  );
}

const pct = (v: number | null) => (v === null ? "—" : `٪${v.toLocaleString("fa-IR")}`);

/** «داشبورد مدیر» — collection rate, overdue, renewal rate and per-marketer sales for a period. */
export function KpiDashboardPage() {
  const [days, setDays] = useState(30);
  const [data, setData] = useState<KpiDashboardDto | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    setData(null);
    setError(null);
    const to = new Date();
    const from = new Date(to.getTime() - (days - 1) * 86400000);
    const iso = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`;
    api
      .get<KpiDashboardDto>(`/kpi?from=${iso(from)}&to=${iso(to)}`)
      .then(setData)
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در بارگذاری داشبورد"));
  }, [days]);

  return (
    <div>
      <div className="mb-4.5 flex items-center justify-between gap-3">
        <h2 className="text-xl font-extrabold tracking-tight text-(--ice)">داشبورد مدیر</h2>
        <div className="flex gap-1">
          {[7, 30, 90, 365].map((d) => (
            <button
              key={d}
              type="button"
              onClick={() => setDays(d)}
              className={`rounded-(--r) border px-2.5 py-1 text-[12px] ${
                d === days ? "border-(--mint) bg-(--mint) text-(--on-mint)" : "border-(--edge-2) text-(--ice)"
              }`}
            >
              {d === 365 ? "یک سال" : `${d} روز`}
            </button>
          ))}
        </div>
      </div>
      {error && (
        <div className="mb-4.5 rounded-(--r) border border-(--ember)/30 bg-(--ember)/10 px-3 py-2 text-[12.5px] text-(--ember)">{error}</div>
      )}
      {!data ? (
        !error && <p className="text-[12.5px] text-(--ice-3)">در حال بارگذاری…</p>
      ) : (
        <>
          <div className="mb-2 text-[12.5px] text-(--ice-3)">
            {toJalaliDisplay(data.from)} تا {toJalaliDisplay(data.to)}
          </div>
          <div className="mb-6 grid grid-cols-2 gap-3 lg:grid-cols-4">
            <Card label="نرخ وصول" value={pct(data.collectionRatePercent)} hint={`${money(data.collectedOfDue)} از ${money(data.dueInPeriod)}`} />
            <Card label="معوقات" value={money(data.overdueOpen)} hint={`${data.overdueInstallmentCount.toLocaleString("fa-IR")} قسط`} />
            <Card label="نرخ تمدید" value={pct(data.renewalRatePercent)} hint={`${data.renewalsConverted.toLocaleString("fa-IR")} تمدید، ${data.renewalsLost.toLocaleString("fa-IR")} از دست رفته`} />
            <Card label="فروش" value={money(data.salesTotal)} hint={`${data.policiesIssued.toLocaleString("fa-IR")} بیمهنامه`} />
          </div>
          <h3 className="mb-2 text-[14px] font-semibold text-(--ice)">فروش به تفکیک بازاریاب</h3>
          <table className="w-full">
            <thead>
              <tr>
                <Th>بازاریاب</Th>
                <Th>تعداد بیمهنامه</Th>
                <Th>جمع فروش</Th>
              </tr>
            </thead>
            <tbody>
              {data.marketers.map((m) => (
                <Tr key={m.marketerId ?? "none"}>
                  <Td>{m.name}</Td>
                  <Td>{m.policyCount.toLocaleString("fa-IR")}</Td>
                  <Td>{money(m.totalReceivable)}</Td>
                </Tr>
              ))}
            </tbody>
          </table>
        </>
      )}
    </div>
  );
}
