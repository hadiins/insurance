import { useEffect, useState } from "react";
import { api, ApiError, getToken, getActiveOrgId } from "../../lib/api";
import { fa, money } from "../../lib/persian";
import { toJalaliDisplay, todayIsoLocal } from "../../lib/jalali";
import { MetricCard } from "../../components/MetricCard";
import { EmptyState } from "../../components/EmptyState";
import { Td, Th, Tr } from "../../components/Table";
import { CheckCircleIcon, ClockIcon, CoinsIcon, SirenIcon } from "@phosphor-icons/react";
import { ErrorBanner } from "../../components/ErrorState";

interface DeferredDownPaymentRow {
  policyId: string;
  policyNumber: string;
  customerFullName: string;
  customerMobile: string | null;
  amount: number;
  dueDate: string;
  received: boolean;
  overdue: boolean;
}

interface DeferredDownPaymentReportDto {
  totalCount: number;
  unreceivedCount: number;
  overdueCount: number;
  unreceivedAmount: number;
  overdueAmount: number;
  rows: DeferredDownPaymentRow[];
}

type StatusFilter = "all" | "outstanding" | "received";

const FILTER_LABEL: Record<StatusFilter, string> = {
  all: "همه",
  outstanding: "دریافت‌نشده",
  received: "دریافت‌شده",
};

/** «گزارش پیش‌پرداخت‌ها» — every policy that carries a promised down-payment date, its receipt
 * state and days past promise (owner decision 2026-11-02). Outstanding promises first. */
export function DeferredDownPaymentsPage() {
  const [report, setReport] = useState<DeferredDownPaymentReportDto | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [filter, setFilter] = useState<StatusFilter>("all");

  useEffect(() => {
    api
      .get<DeferredDownPaymentReportDto>("/reports/deferred-down-payments")
      .then(setReport)
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در بارگذاری گزارش"));
  }, []);

  async function exportXlsx() {
    const token = getToken();
    const orgId = getActiveOrgId();
    const headers = new Headers();
    if (token) headers.set("Authorization", `Bearer ${token}`);
    if (orgId) headers.set("X-Organization-Id", orgId);

    const response = await fetch("/api/reports/deferred-down-payments/export", { headers });
    if (!response.ok) {
      setError("خروجی اکسل ناموفق بود.");
      return;
    }
    const blob = await response.blob();
    const url = URL.createObjectURL(blob);
    const link = document.createElement("a");
    link.href = url;
    link.download = `deferred-down-payments-${todayIsoLocal()}.xlsx`;
    link.click();
    URL.revokeObjectURL(url);
  }

  const rows =
    report?.rows.filter((r) =>
      filter === "all" ? true : filter === "received" ? r.received : !r.received
    ) ?? [];

  return (
    <div>
      <div className="mb-1 flex items-center justify-between">
        <h2 className="text-xl font-extrabold tracking-tight text-(--ice)">
          پیش‌پرداخت‌های <em className="font-extralight not-italic text-(--ice-2)">معوق</em>
        </h2>
        {report && report.rows.length > 0 && (
          <button
            type="button"
            onClick={exportXlsx}
            className="rounded-(--r) border border-(--edge-2) bg-(--btn-bg) px-4 py-2 text-[12.5px] font-semibold text-(--ice-2) transition-colors hover:bg-(--btn-hov) hover:text-(--ice)"
          >
            خروجی اکسل
          </button>
        )}
      </div>
      <div className="mb-4.5 text-[12.5px] text-(--ice-3)">
        وضعیت پیش‌پرداخت هر بیمه‌نامه نسبت به تاریخ تعهدش — موارد دریافت‌نشده و گذشته از موعد در صدر
      </div>

      <ErrorBanner message={error} className="mb-4.5 text-[12.5px]" />

      {report && (
        <div className="mb-4.5 grid grid-cols-2 gap-3 xl:grid-cols-4">
          <MetricCard icon={CoinsIcon} label="جمع پیش‌پرداخت معوق" value={report.unreceivedAmount} tone="amber" />
          <MetricCard icon={ClockIcon} label="گذشته از موعد (مبلغ)" value={report.overdueAmount} tone="ember" />
          <MetricCard icon={SirenIcon} label="تعداد دریافت‌نشده" value={report.unreceivedCount} tone="amber" />
          <MetricCard icon={CheckCircleIcon} label="دریافت‌شده" value={report.totalCount - report.unreceivedCount} tone="mint" />
        </div>
      )}

      {report !== null && report.rows.length === 0 ? (
        <EmptyState
          icon={CheckCircleIcon}
          title="هیچ پیش‌پرداختِ وعده‌داده‌ای وجود ندارد"
          description="هیچ بیمه‌نامه‌ای با تاریخ تعهد پیش‌پرداخت ثبت نشده است."
        />
      ) : (
        <div className="overflow-hidden rounded-(--r-lg) border border-(--edge) bg-(--pane)">
          <div className="flex items-center justify-between border-b border-(--edge) px-3 py-2.5">
            <div className="text-[12.5px] font-semibold text-(--ice-2)">
              وضعیت پیش‌پرداخت‌ها
              {report && (
                <span className="ms-2 text-[11.5px] font-normal text-(--ice-3)">
                  {fa(rows.length)} مورد
                </span>
              )}
            </div>
            <div className="flex gap-1.5">
              {(Object.keys(FILTER_LABEL) as StatusFilter[]).map((key) => (
                <button
                  key={key}
                  type="button"
                  onClick={() => setFilter(key)}
                  className={`rounded-full px-3 py-1 text-[11.5px] font-semibold transition-colors ${
                    filter === key
                      ? "bg-(--mint) text-(--on-mint)"
                      : "border border-(--edge-2) text-(--ice-3) hover:bg-(--hov)"
                  }`}
                >
                  {FILTER_LABEL[key]}
                </button>
              ))}
            </div>
          </div>
          <div className="table-scroll overflow-x-auto">
                      <table className="w-full min-w-[700px] border-collapse">
                        <thead>
                          <tr>
                            {["مشتری", "موبایل", "بیمه‌نامه", "مبلغ (تومان)", "تاریخ تعهد", "وضعیت"].map((h) => (
                              <Th key={h}>{h}</Th>
                            ))}
                          </tr>
                        </thead>
                        <tbody>
                          {rows.map((r) => (
                            <Tr key={r.policyId}>
                              <Td className="py-2.5 font-semibold">{r.customerFullName}</Td>
                              <Td className="py-2.5 !text-[12.5px] tabular-nums text-(--ice-3)" ltr>
                                {r.customerMobile ?? "—"}
                              </Td>
                              <Td className="py-2.5 !text-[12.5px] tabular-nums text-(--ice-3)">{r.policyNumber}</Td>
                              <Td className="py-2.5 font-extrabold tabular-nums">{money(r.amount)}</Td>
                              <Td className="py-2.5 !text-[12.5px] tabular-nums text-(--ice-2)">
                                {toJalaliDisplay(r.dueDate)}
                              </Td>
                              <Td className="py-2.5">
                                {r.received ? (
                                  <span className="rounded-full bg-(--mint)/15 px-2.5 py-0.5 text-[11px] font-bold text-(--mint)">دریافت‌شده</span>
                                ) : r.overdue ? (
                                  <span className="rounded-full bg-(--ember)/15 px-2.5 py-0.5 text-[11px] font-bold text-(--ember)">گذشته از موعد</span>
                                ) : (
                                  <span className="rounded-full bg-(--amber)/15 px-2.5 py-0.5 text-[11px] font-bold text-(--amber)">معوق</span>
                                )}
                              </Td>
                            </Tr>
                          ))}
                          {report === null && !error && (
                            <tr>
                              <td colSpan={6} className="px-3 py-6 text-center text-[12.5px] text-(--ice-3)">در حال بارگذاری…</td>
                            </tr>
                          )}
                          {report !== null && rows.length === 0 && (
                            <tr>
                              <td colSpan={6} className="px-3 py-6 text-center text-[12.5px] text-(--ice-3)">
                                موردی با این فیلتر نیست.
                              </td>
                            </tr>
                          )}
                        </tbody>
                      </table>
          </div>
        </div>
      )}
    </div>
  );
}
