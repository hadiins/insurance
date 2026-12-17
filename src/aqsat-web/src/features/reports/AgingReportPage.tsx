import { useTabsStore } from "../../app/store/tabsStore";
import { useEffect, useState } from "react";
import { api, ApiError, getToken, getActiveOrgId } from "../../lib/api";
import { fa, money } from "../../lib/persian";
import { toJalaliDisplay, todayIsoLocal } from "../../lib/jalali";
import { MetricCard } from "../../components/MetricCard";
import { EmptyState } from "../../components/EmptyState";
import { Td, Th, Tr } from "../../components/Table";
import { Breadcrumb } from "../../components/Breadcrumb";
import { useUrlParam } from "../../lib/useUrlParam";
import { AlarmIcon, BriefcaseIcon, CheckCircleIcon, ClockIcon, ShieldIcon, SirenIcon } from "@phosphor-icons/react";
import { ErrorBanner } from "../../components/ErrorState";

/** Keyboard-reachable clickable card: Enter/Space activate it like a click. */
function press(onActivate: () => void, pressed?: boolean) {
  return {
    role: "button",
    tabIndex: 0,
    "aria-pressed": pressed,
    onClick: onActivate,
    onKeyDown: (e: { key: string; preventDefault(): void }) => {
      if (e.key === "Enter" || e.key === " ") {
        e.preventDefault();
        onActivate();
      }
    },
  };
}
interface AgingReportRow {
  customerId: string;
  customerFullName: string;
  customerMobile: string | null;
  openCount: number;
  currentAmount: number;
  overdue1To30: number;
  overdue31To60: number;
  overdue60Plus: number;
  totalOpen: number;
  oldestOverdueDueDate: string | null;
  provisionedAmount: number;
  receivableOpen: number;
}

const BUCKET_LABEL: Record<string, string> = {
  current: "جاری",
  "1-30": "۱ تا ۳۰ روز",
  "31-60": "۳۱ تا ۶۰ روز",
  "60+": "بیش از ۶۰ روز",
};

interface AgingReportDto {
  totalCurrentAmount: number;
  totalOverdue1To30: number;
  totalOverdue31To60: number;
  totalOverdue60Plus: number;
  totalOpen: number;
  rows: AgingReportRow[];
  totalProvisioned: number;
}

/** «سنی معوقات» — every customer's open installments bucketed by days past due, worst debtors
 * first. Buckets hold the remaining balance, never the original amount. */
export function AgingReportPage() {
  const openTab = useTabsStore((s) => s.openTab);
  const [report, setReport] = useState<AgingReportDto | null>(null);
  const [error, setError] = useState<string | null>(null);
  // Clicking a bucket card narrows the list (and the Excel export) to customers owing in it.
  // The drill level lives in the URL so a filtered report can be refreshed or shared.
  const [bucket, setBucketParam] = useUrlParam<string>("aging.bucket", "");
  const setBucket = (next: string | null) => setBucketParam(next ?? "");
  const bucketQuery = bucket ? `?bucket=${encodeURIComponent(bucket)}` : "";

  useEffect(() => {
    api
      .get<AgingReportDto>(`/reports/aging${bucketQuery}`)
      .then(setReport)
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در بارگذاری گزارش"));
  }, [bucketQuery]);

  const toggle = (b: string) => setBucket(bucket === b ? null : b);
  const ring = (b: string) => `cursor-pointer rounded-(--r-lg) ${bucket === b ? "ring-2 ring-(--mint)" : ""}`;

  async function exportXlsx() {
    const token = getToken();
    const orgId = getActiveOrgId();
    const headers = new Headers();
    if (token) headers.set("Authorization", `Bearer ${token}`);
    if (orgId) headers.set("X-Organization-Id", orgId);

    const response = await fetch(`/api/reports/aging/export${bucketQuery}`, { headers });
    if (!response.ok) {
      setError("خروجی اکسل ناموفق بود.");
      return;
    }
    const blob = await response.blob();
    const url = URL.createObjectURL(blob);
    const link = document.createElement("a");
    link.href = url;
    link.download = `aging-${todayIsoLocal()}.xlsx`;
    link.click();
    URL.revokeObjectURL(url);
  }

  return (
    <div>
      <div className="mb-1 flex items-center justify-between">
        <h2 className="text-xl font-extrabold tracking-tight text-(--ice)">
          سنی <em className="font-extralight not-italic text-(--ice-2)">معوقات</em>
        </h2>
        {report && report.rows.length > 0 && (
          <button
            type="button"
            onClick={exportXlsx}
            className="whitespace-nowrap rounded-(--r) border border-(--edge-2) bg-(--btn-bg) px-4 py-2 text-[12.5px] font-semibold text-(--ice-2) transition-colors hover:bg-(--btn-hov) hover:text-(--ice)"
          >
            خروجی اکسل
          </button>
        )}
      </div>
      <div className="mb-4.5 text-[12.5px] text-(--ice-3)">
        اقساط باز مشتریان به تفکیک روزهای تأخیر — بر پایهٔ ماندهٔ هر قسط؛ «ذخیره‌شده» بخشی است که
        طبق پله‌های ذخیره در سود و زیان هزینه شده، و «ماندهٔ تأمین‌نشده» همان ماندهٔ قابل وصول است.
        مطالبهٔ ناشی از ابطال بیمه‌نامه هم در همین سطل‌ها شمرده می‌شود و در ستون «مطالبات ابطال» جدا دیده می‌شود.
      </div>

      <Breadcrumb
        items={[
          { label: "گزارش‌ها" },
          { label: "سنی معوقات", onClick: bucket ? () => setBucket(null) : undefined },
          ...(bucket ? [{ label: BUCKET_LABEL[bucket] ?? bucket }] : []),
        ]}
      />

      <ErrorBanner message={error} className="mb-4.5 text-[12.5px]" />

      {report && (
        <div className="mb-4.5 grid grid-cols-2 gap-3 sm:grid-cols-3 lg:grid-cols-6">
          <div className={ring("current")} {...press(() => toggle("current"), bucket === "current")}><MetricCard icon={CheckCircleIcon} label="جاری" value={report.totalCurrentAmount} /></div>
          <div className={ring("1-30")} {...press(() => toggle("1-30"), bucket === "1-30")}><MetricCard icon={ClockIcon} label="۱ تا ۳۰ روز" value={report.totalOverdue1To30} tone="amber" /></div>
          <div className={ring("31-60")} {...press(() => toggle("31-60"), bucket === "31-60")}><MetricCard icon={AlarmIcon} label="۳۱ تا ۶۰ روز" value={report.totalOverdue31To60} tone="ember" /></div>
          <div className={ring("60+")} {...press(() => toggle("60+"), bucket === "60+")}><MetricCard icon={SirenIcon} label="بیش از ۶۰ روز" value={report.totalOverdue60Plus} tone="ember" /></div>
          <div className="cursor-pointer" {...press(() => setBucket(null))}><MetricCard icon={BriefcaseIcon} label="جمع بدهی باز" value={report.totalOpen} tone="mint" /></div>
          <div className="cursor-pointer" {...press(() => setBucket(null))}><MetricCard icon={ShieldIcon} label="ذخیره‌شده" value={report.totalProvisioned} tone="amber" /></div>
        </div>
      )}

      {report !== null && report.rows.length === 0 ? (
        <EmptyState
          icon={CheckCircleIcon}
          title="هیچ قسط بازی وجود ندارد"
          description="در حال حاضر هیچ مشتری‌ای قسط باز ندارد؛ همهٔ اقساط تسویه شده‌اند."
        />
      ) : (
        <div className="table-scroll overflow-x-auto rounded-(--r-lg) border border-(--edge) bg-(--pane)">
          <div className="border-b border-(--edge) px-3 py-2.5 text-[12.5px] font-semibold text-(--ice-2)">
            به تفکیک مشتری
            {report && <span className="ms-2 text-[11.5px] font-normal text-(--ice-3)">{fa(report.rows.length)} مشتری</span>}
          </div>
          <table className="w-full min-w-[980px] border-collapse">
            <thead>
              <tr>
                {["مشتری", "موبایل", "تعداد قسط باز", "جاری", "۱ تا ۳۰ روز", "۳۱ تا ۶۰ روز", "بیش از ۶۰ روز", "جمع بدهی", "قدیمی‌ترین قسط سررسیدشده", "ذخیره‌شده", "ماندهٔ تأمین‌نشده", "مطالبات ابطال"].map((h) => (
                  <Th key={h}>{h}</Th>
                ))}
              </tr>
            </thead>
            <tbody>
              {report?.rows.map((r) => (
                <Tr key={r.customerId} onClick={() => openTab({ navType: "customer-file", page: "customer-file", kind: "multi-record", recordId: r.customerId, title: r.customerFullName, payload: { customerId: r.customerId } })}>
                  <Td className="py-2.5 font-semibold">{r.customerFullName}</Td>
                  <Td className="py-2.5 !text-[12.5px] tabular-nums text-(--ice-3)" ltr>{r.customerMobile ?? "—"}</Td>
                  <Td className="py-2.5 !text-[12.5px] tabular-nums text-(--ice-3)">{fa(r.openCount)}</Td>
                  <Td className="py-2.5 !text-[12.5px] font-bold tabular-nums text-(--ice-2)">{money(r.currentAmount)}</Td>
                  <Td className="py-2.5 !text-[12.5px] font-bold tabular-nums text-(--amber)">{money(r.overdue1To30)}</Td>
                  <Td className="py-2.5 !text-[12.5px] font-bold tabular-nums text-(--ember)">{money(r.overdue31To60)}</Td>
                  <Td className="py-2.5 !text-[12.5px] font-bold tabular-nums text-(--ember)">{money(r.overdue60Plus)}</Td>
                  <Td className="py-2.5 font-extrabold tabular-nums">{money(r.totalOpen)}</Td>
                  <Td className="py-2.5 !text-[12.5px] tabular-nums text-(--ice-3)">
                    {r.oldestOverdueDueDate ? toJalaliDisplay(r.oldestOverdueDueDate) : "—"}
                  </Td>
                  <Td className="py-2.5 !text-[12.5px] font-bold tabular-nums text-(--amber)">{money(r.provisionedAmount)}</Td>
                  <Td className="py-2.5 !text-[12.5px] font-extrabold tabular-nums">{money(r.totalOpen - r.provisionedAmount)}</Td>
                  <Td className="py-2.5 !text-[12.5px] font-bold tabular-nums text-(--amber)">{r.receivableOpen > 0 ? money(r.receivableOpen) : "—"}</Td>
                </Tr>
              ))}
              {report === null && !error && (
                <tr>
                  <td colSpan={12} className="px-3 py-6 text-center text-[12.5px] text-(--ice-3)">در حال بارگذاری…</td>
                </tr>
              )}
            </tbody>
          </table>
        </div>
      )}
    </div>
  );
}
