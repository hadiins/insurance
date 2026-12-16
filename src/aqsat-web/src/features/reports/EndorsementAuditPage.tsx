import { useEffect, useState } from "react";
import { api, ApiError } from "../../lib/api";
import { useAuthStore } from "../../app/store/authStore";
import { fa, money } from "../../lib/persian";
import { toJalaliDisplay } from "../../lib/jalali";
import { MetricCard } from "../../components/MetricCard";
import { EmptyState } from "../../components/EmptyState";
import { Td, Th, Tr } from "../../components/Table";
import { ErrorBanner } from "../../components/ErrorState";
import { CheckCircleIcon, CoinsIcon, ReceiptIcon, WarningIcon } from "@phosphor-icons/react";
import { EndorsementReceiptDrawer, type EndorsementReceiptTarget } from "./EndorsementReceiptDrawer";

interface EndorsementAuditRow {
  policyId: string;
  policyNumber: string;
  customerFullName: string;
  issueDate: string;
  status: string;
  policyTotal: number;
  collected: number;
  endorsementCollected: number;
  outstanding: number;
  customerCredit: number;
  endorsementCount: number;
  premiumDelta: number;
  serviceFeeDelta: number;
  leviesDelta: number;
  collectibleTotal: number;
  missingCollectibleCount: number;
  recordedCommission: number;
  releasedCommission: number;
  expectedCommission: number | null;
  commissionGap: number;
  flags: string[];
  endorsements: {
    id: string;
    endorsementNo: string;
    type: string;
    collectible: number;
    collected: number;
    remaining: number;
  }[];
}

interface EndorsementAuditReportDto {
  policyCount: number;
  debtorCount: number;
  debtorAmount: number;
  creditCount: number;
  creditAmount: number;
  commissionGapCount: number;
  commissionGapAmount: number;
  missingCollectibleCount: number;
  rows: EndorsementAuditRow[];
}

/** Codes the API returns; the Persian label lives here, like every other status in the app. */
const FLAG_LABEL: Record<string, { text: string; tone: "ember" | "amber" | "neutral" }> = {
  debtor: { text: "بدهکار", tone: "ember" },
  customer_credit: { text: "بستانکاری مشتری", tone: "amber" },
  commission_gap: { text: "پورسانت افزایش ثبت نشده", tone: "amber" },
  collectible_missing: { text: "مبلغ الحاقیه ثبت نشده", tone: "neutral" },
};

/**
 * «الحاقیه‌های نقدی» — a read-only audit of cash policies that carry endorsements.
 *
 * A cash policy has no schedule: an endorsement that raises the total makes a fully-paid policy a
 * debtor without changing anything visible on its file, and the single full-policy commission slice
 * keeps the old premium base. This page lists both cases so they can be decided one by one — it
 * offers no repair button on purpose, because a financial correction must be an approved operation,
 * not a click on a report.
 */
export function EndorsementAuditPage() {
  const [report, setReport] = useState<EndorsementAuditReportDto | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [onlyProblems, setOnlyProblems] = useState(true);
  const [receiptTarget, setReceiptTarget] = useState<EndorsementReceiptTarget | null>(null);
  const permissions = useAuthStore((s) => s.user?.permissions) ?? [];
  // The receipt endpoint needs both permissions; showing the button to a report-only reader would
  // only produce a 403 after the operator filled in the whole form.
  const canReceive = permissions.includes("Policy.Write") && permissions.includes("Payment.Write");

  // A receipt changes the balance, the released commission and possibly the flags, so the whole
  // report is reloaded after one is recorded — a locally patched row would drift.
  function load() {
    api
      .get<EndorsementAuditReportDto>("/reports/endorsement-audit")
      .then(setReport)
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در بارگذاری گزارش"));
  }

  useEffect(() => {
    load();
  }, []);

  const rows =
    report?.rows.filter((r) => (onlyProblems ? r.flags.length > 0 : true)) ?? [];

  return (
    <div>
      <div className="mb-1 flex items-center justify-between">
        <h2 className="text-xl font-extrabold tracking-tight text-(--ice)">
          الحاقیه‌های <em className="font-extralight not-italic text-(--ice-2)">نقدی</em>
        </h2>
        <button
          type="button"
          onClick={() => setOnlyProblems((v) => !v)}
          className={`rounded-full px-3 py-1 text-[11.5px] font-semibold transition-colors ${
            onlyProblems
              ? "bg-(--mint) text-(--on-mint)"
              : "border border-(--edge-2) text-(--ice-3) hover:bg-(--hov)"
          }`}
        >
          فقط موارد نیازمند بررسی
        </button>
      </div>
      <div className="mb-4.5 text-[12.5px] text-(--ice-3)">
        بیمه‌نامه‌های نقدی که الحاقیه دارند — مانده، بستانکاری مشتری و اختلاف پورسانت. این گزارش فقط
        می‌خواند و هیچ مبلغی را اصلاح نمی‌کند.
      </div>

      <ErrorBanner message={error} className="mb-4.5 text-[12.5px]" />

      {report && (
        <div className="mb-4.5 grid grid-cols-2 gap-3 xl:grid-cols-4">
          <MetricCard icon={WarningIcon} label="بیمه‌نامهٔ بدهکار (مبلغ)" value={report.debtorAmount} tone="ember" />
          <MetricCard icon={CoinsIcon} label="بستانکاری مشتری" value={report.creditAmount} tone="amber" />
          <MetricCard icon={ReceiptIcon} label="اختلاف پورسانت" value={report.commissionGapAmount} tone="amber" />
          <MetricCard icon={CheckCircleIcon} label="الحاقیهٔ بدون مبلغ ثبت‌شده" value={report.missingCollectibleCount} tone="amber" />
        </div>
      )}

      {report !== null && report.rows.length === 0 ? (
        <EmptyState
          icon={CheckCircleIcon}
          title="الحاقیه‌ای روی بیمه‌نامهٔ نقدی ثبت نشده است"
          description="هیچ بیمه‌نامهٔ نقدی‌ای الحاقیه ندارد؛ موردی برای بررسی نیست."
        />
      ) : (
        <div className="overflow-hidden rounded-(--r-lg) border border-(--edge) bg-(--pane)">
          <div className="flex items-center justify-between border-b border-(--edge) px-3 py-2.5">
            <div className="text-[12.5px] font-semibold text-(--ice-2)">
              وضعیت بیمه‌نامه‌های نقدی دارای الحاقیه
              {report && (
                <span className="ms-2 text-[11.5px] font-normal text-(--ice-3)">
                  {fa(rows.length)} از {fa(report.policyCount)} مورد
                </span>
              )}
            </div>
          </div>
          <div className="table-scroll overflow-x-auto">
            <table className="w-full min-w-[1080px] border-collapse">
              <thead>
                <tr>
                  {[
                    "بیمه‌نامه",
                    "مشتری",
                    "تاریخ صدور",
                    "مبلغ کل",
                    "دریافت‌شده",
                    "دریافت روی الحاقیه",
                    "مانده",
                    "الحاقیه",
                    "تغییر حق بیمه",
                    "پورسانت ثبت‌شده",
                    "پورسانت آزادشده",
                    "پورسانت انتظاری",
                    "وضعیت",
                    "دریافت",
                  ].map((h) => (
                    <Th key={h}>{h}</Th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {rows.map((r) => (
                  <Tr key={r.policyId}>
                    <Td className="py-2.5 !text-[12.5px] tabular-nums text-(--ice-2)">{r.policyNumber}</Td>
                    <Td className="py-2.5 font-semibold">{r.customerFullName}</Td>
                    <Td className="py-2.5 !text-[12.5px] tabular-nums text-(--ice-3)">{toJalaliDisplay(r.issueDate)}</Td>
                    <Td className="py-2.5 tabular-nums">{money(r.policyTotal)}</Td>
                    <Td className="py-2.5 tabular-nums text-(--ice-2)">{money(r.collected)}</Td>
                    <Td className="py-2.5 tabular-nums text-(--ice-2)">{money(r.endorsementCollected)}</Td>
                    <Td className="py-2.5 tabular-nums">
                      {r.outstanding > 0 ? (
                        <span className="font-bold text-(--ember)">بدهکار {money(r.outstanding)}</span>
                      ) : r.customerCredit > 0 ? (
                        <span className="font-bold text-(--amber)">بستانکار {money(r.customerCredit)}</span>
                      ) : (
                        <span className="text-(--ice-3)">تسویه</span>
                      )}
                    </Td>
                    <Td className="py-2.5 tabular-nums text-(--ice-2)">
                      {fa(r.endorsementCount)}
                      <span className="ms-1 text-[11px] text-(--ice-3)">({money(r.collectibleTotal)})</span>
                    </Td>
                    <Td className="py-2.5 tabular-nums">
                      {r.premiumDelta === 0 ? (
                        <span className="text-(--ice-3)">—</span>
                      ) : (
                        <span className={r.premiumDelta < 0 ? "font-bold text-(--amber)" : "font-bold text-(--mint)"}>
                          {r.premiumDelta < 0 ? "−" : "+"}
                          {money(Math.abs(r.premiumDelta))}
                        </span>
                      )}
                    </Td>
                    <Td className="py-2.5 tabular-nums text-(--ice-2)">{money(r.recordedCommission)}</Td>
                    <Td className="py-2.5 tabular-nums">
                      <span className={r.releasedCommission < r.recordedCommission ? "text-(--amber)" : "text-(--ice-2)"}>
                        {money(r.releasedCommission)}
                      </span>
                    </Td>
                    <Td className="py-2.5 tabular-nums">
                      {r.expectedCommission === null ? (
                        <span className="text-(--ice-3)">نرخ تنظیم نشده</span>
                      ) : (
                        <span className={r.commissionGap > 0 ? "font-bold text-(--amber)" : "text-(--ice-2)"}>
                          {money(r.expectedCommission)}
                        </span>
                      )}
                    </Td>
                    <Td className="py-2.5">
                      <div className="flex flex-wrap gap-1">
                        {r.flags.length === 0 ? (
                          <span className="rounded-full bg-(--mint)/15 px-2.5 py-0.5 text-[11px] font-bold text-(--mint)">
                            بی‌اشکال
                          </span>
                        ) : (
                          r.flags.map((flag) => {
                            const meta = FLAG_LABEL[flag];
                            const tone =
                              meta?.tone === "ember"
                                ? "bg-(--ember)/15 text-(--ember)"
                                : meta?.tone === "amber"
                                  ? "bg-(--amber)/15 text-(--amber)"
                                  : "bg-(--hov) text-(--ice-3)";
                            return (
                              <span key={flag} className={`rounded-full px-2.5 py-0.5 text-[11px] font-bold ${tone}`}>
                                {meta?.text ?? flag}
                              </span>
                            );
                          })
                        )}
                      </div>
                    </Td>
                    <Td className="py-2.5">
                      {r.outstanding > 0 && canReceive ? (
                        <button
                          type="button"
                          onClick={() =>
                            setReceiptTarget({
                              policyId: r.policyId,
                              policyNumber: r.policyNumber,
                              customerFullName: r.customerFullName,
                              outstanding: r.outstanding,
                              endorsements: r.endorsements,
                            })
                          }
                          className="rounded-(--r) border border-(--edge-2) bg-(--btn-bg) px-2.5 py-1 text-[11.5px] font-semibold text-(--ice) transition-colors hover:bg-(--btn-hov)"
                        >
                          دریافت
                        </button>
                      ) : (
                        <span className="text-[11.5px] text-(--ice-3)">—</span>
                      )}
                    </Td>
                  </Tr>
                ))}
                {report === null && !error && (
                  <tr>
                    <td colSpan={14} className="px-3 py-6 text-center text-[12.5px] text-(--ice-3)">
                      در حال بارگذاری…
                    </td>
                  </tr>
                )}
                {report !== null && rows.length === 0 && (
                  <tr>
                    <td colSpan={14} className="px-3 py-6 text-center text-[12.5px] text-(--ice-3)">
                      موردی نیازمند بررسی نیست.
                    </td>
                  </tr>
                )}
              </tbody>
            </table>
          </div>
        </div>
      )}

      <EndorsementReceiptDrawer
        target={receiptTarget}
        onClose={() => setReceiptTarget(null)}
        onRecorded={load}
      />
    </div>
  );
}
