import { useEffect, useState } from "react";
import { api, ApiError } from "../../lib/api";
import { money } from "../../lib/persian";
import { toJalaliDisplay } from "../../lib/jalali";
import { Td, Th, Tr } from "../../components/Table";

interface CashFlowForecastBucketDto {
  from: string;
  to: string;
  installmentsDue: number;
  chequesDue: number;
}

interface CashFlowForecastDto {
  from: string;
  to: string;
  overdueOpen: number;
  insurerPayable: number;
  weeks: CashFlowForecastBucketDto[];
}

/** «پیشبینی جریان نقدی» — expected inflows by week (open installments + held cheques), with the
 * overdue balance and the insurer payable shown beside them. */
export function CashFlowForecast() {
  const [days, setDays] = useState(30);
  const [data, setData] = useState<CashFlowForecastDto | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    setData(null);
    api
      .get<CashFlowForecastDto>(`/cash-flow/forecast?days=${days}`)
      .then(setData)
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در بارگذاری پیشبینی"));
  }, [days]);

  const total = data ? data.weeks.reduce((s, w) => s + w.installmentsDue + w.chequesDue, 0) : 0;

  return (
    <section className="mb-6 rounded-(--r) border border-(--edge-2) p-4">
      <div className="mb-3 flex items-center justify-between gap-3">
        <h2 className="text-[15px] font-semibold text-(--ice)">پیشبینی جریان نقدی</h2>
        <div className="flex gap-1">
          {[30, 60, 90].map((d) => (
            <button
              key={d}
              type="button"
              onClick={() => setDays(d)}
              className={`rounded-(--r) border px-2.5 py-1 text-[12px] ${
                d === days ? "border-(--mint) bg-(--mint) text-(--on-mint)" : "border-(--edge-2) text-(--ice)"
              }`}
            >
              {d} روز
            </button>
          ))}
        </div>
      </div>
      {error && <p className="mb-2 text-[12.5px] text-(--ember)">{error}</p>}
      {!data ? (
        !error && <p className="text-[12.5px] text-(--ice-3)">در حال بارگذاری…</p>
      ) : (
        <>
          <div className="mb-3 grid grid-cols-1 gap-3 text-[12.5px] sm:grid-cols-2 lg:grid-cols-3">
            <div>
              <div className="text-(--ice-3)">دریافتی پیشبینیشده</div>
              <div className="text-[15px] font-semibold text-(--ice)">{money(total)}</div>
            </div>
            <div>
              <div className="text-(--ice-3)">معوق (سررسید گذشته)</div>
              <div className="text-[15px] font-semibold text-(--ember)">{money(data.overdueOpen)}</div>
            </div>
            <div>
              <div className="text-(--ice-3)">بدهی واریزنشده به بیمهگر</div>
              <div className="text-[15px] font-semibold text-(--ice)">{money(data.insurerPayable)}</div>
            </div>
          </div>
          <table className="w-full">
            <thead>
              <tr>
                <Th>هفته</Th>
                <Th>اقساط</Th>
                <Th>چکها</Th>
                <Th>جمع</Th>
              </tr>
            </thead>
            <tbody>
              {data.weeks.map((w) => (
                <Tr key={w.from}>
                  <Td>
                    {toJalaliDisplay(w.from)} تا {toJalaliDisplay(w.to)}
                  </Td>
                  <Td>{money(w.installmentsDue)}</Td>
                  <Td>{money(w.chequesDue)}</Td>
                  <Td>{money(w.installmentsDue + w.chequesDue)}</Td>
                </Tr>
              ))}
            </tbody>
          </table>
        </>
      )}
    </section>
  );
}
