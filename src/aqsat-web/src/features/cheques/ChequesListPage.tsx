import { useCallback, useEffect, useState } from "react";
import { useTabsStore } from "../../app/store/tabsStore";
import { useTabKey } from "../shell/TabContext";
import { useLiveReload } from "../shell/useLiveReload";
import { api, ApiError } from "../../lib/api";
import { fa, money } from "../../lib/persian";
import { toJalaliDateTimeDisplay, toJalaliDisplay } from "../../lib/jalali";
import { StatusBadge } from "../../components/StatusBadge";
import { Table, Td, Th, Tr } from "../../components/Table";
import { EmptyState } from "../../components/EmptyState";
import { SlideOver } from "../../components/SlideOver";
import { FILTER_SELECT } from "../../components/form";
import { ReceiptIcon, ArrowSquareOutIcon } from "@phosphor-icons/react";
import { ChequeCalendar } from "./ChequeCalendar";
import { ErrorBanner } from "../../components/ErrorState";

interface ChequesFilterPayload {
  status?: string;
  upcomingDays?: string;
}

interface UnifiedChequeRowDto {
  source: "Collateral" | "Payment";
  id: string;
  policyId: string;
  policyNumber: string;
  customerName: string;
  chequeNumber: string | null;
  sayadId: string | null;
  bankName: string;
  amount: number;
  dueDate: string | null;
  status: "Held" | "AtBank" | "Cleared" | "Bounced" | "Returned";
  presenterName: string | null;
  cashBoxName: string | null;
}

interface ChequeDetailDto {
  cheque: UnifiedChequeRowDto;
  timeline: { actorDisplayName: string; occurredAt: string; description: string }[];
}

const SOURCE_LABEL: Record<UnifiedChequeRowDto["source"], string> = {
  Collateral: "وثیقهٔ صیادی",
  Payment: "چک دریافتی",
};

const STATUS_LABEL: Record<UnifiedChequeRowDto["status"], string> = {
  Held: "نزد نماینده",
  AtBank: "نزد بانک",
  Cleared: "پاس‌شده",
  Bounced: "برگشتی",
  Returned: "عودت به مشتری",
};

const STATUS_TONE: Record<UnifiedChequeRowDto["status"], "mint" | "moss" | "amber" | "ember" | "neutral"> = {
  Held: "mint",
  AtBank: "amber",
  Cleared: "moss",
  Bounced: "ember",
  // Deliberately not red: a returned cheque is a normal business event, while «برگشتی» is the
  // bank refusing it and must stay the alarming one.
  Returned: "neutral",
};

/** GET /api/cheques merges guarantee cheques (Collateral) with cheques received toward payments
 * (PaymentCheque). Status changes dispatch to the matching per-source endpoint — PaymentCheque's
 * bounce path reverses the payment via PaymentReversalService, so it must stay the only route. */
export function ChequesListPage() {
  const tabKey = useTabKey();
  const tab = useTabsStore((s) => s.tabs.find((t) => t.key === tabKey));
  const openTab = useTabsStore((s) => s.openTab);
  const initial = (tab?.payload as ChequesFilterPayload | undefined) ?? {};

  const [rows, setRows] = useState<UnifiedChequeRowDto[] | null>(null);
  const [statusFilter, setStatusFilter] = useState(initial.status ?? "");
  const [upcomingOnly, setUpcomingOnly] = useState(Boolean(initial.upcomingDays));
  const [sourceFilter, setSourceFilter] = useState<"" | "Collateral" | "Payment">("");
  const [error, setError] = useState<string | null>(null);
  const [showCalendar, setShowCalendar] = useState(false);
  const [dayFilter, setDayFilter] = useState<string | null>(null);
  const [quickView, setQuickView] = useState<UnifiedChequeRowDto | null>(null);
  const [quickDetail, setQuickDetail] = useState<ChequeDetailDto | null>(null);
  const [quickError, setQuickError] = useState<string | null>(null);

  const reload = useCallback(() => {
    const params = new URLSearchParams();
    if (statusFilter) params.set("status", statusFilter);
    if (upcomingOnly) params.set("upcomingDays", "30");
    api
      .get<UnifiedChequeRowDto[]>(`/cheques?${params.toString()}`)
      .then((data) => {
        setRows(data);
        setError(null);
      })
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در بارگذاری فهرست چک‌ها"));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [statusFilter, upcomingOnly]);

  useEffect(() => {
    reload();
  }, [reload]);

  useLiveReload(reload);

  // AGENTS.md §1.4 — the row opens a slide-over with the amount breakdown, the audit timeline and
  // the actions allowed *for this status*, instead of jumping away from the list.
  const quickId = quickView?.id ?? null;
  const quickSource = quickView?.source ?? null;
  const loadQuickDetail = useCallback(() => {
    if (!quickId || !quickSource) return;
    api
      .get<ChequeDetailDto>(`/cheques/${quickId}?source=${quickSource}`)
      .then((data) => {
        setQuickDetail(data);
        setQuickError(null);
      })
      .catch((err) => setQuickError(err instanceof ApiError ? err.message : "خطا در بارگذاری جزئیات چک"));
  }, [quickId, quickSource]);

  useEffect(() => {
    setQuickDetail(null);
    setQuickError(null);
    loadQuickDetail();
  }, [loadQuickDetail]);

  function openQuick(row: UnifiedChequeRowDto) {
    setQuickView(row);
  }

  function closeQuick() {
    setQuickView(null);
    setQuickDetail(null);
    setQuickError(null);
  }

  async function setStatus(row: UnifiedChequeRowDto, status: UnifiedChequeRowDto["status"]) {
    setError(null);
    const path = row.source === "Collateral" ? "/collateral" : "/payment-cheques";
    try {
      await api.put(`${path}/${row.id}/status`, { status });
      reload();
      if (quickId === row.id) loadQuickDetail();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "به‌روزرسانی وضعیت ناموفق بود.");
    }
  }

  /** عودت به مشتری — the agency hands the cheque back. For a payment cheque this must unwind the
   * payment it backed (the server does that through the same reversal a bounce uses), so it asks
   * first: an accidental click would reopen an installment and pull a commission back. */
  function returnToCustomer(row: UnifiedChequeRowDto) {
    const message =
      row.source === "Payment"
        ? "چک به مشتری عودت داده شود؟ پرداختی که با این چک ثبت شده برگشت می‌خورد و قسط مربوطه دوباره باز می‌شود."
        : "چک وثیقه به مشتری عودت داده شود؟ این وضعیت پایانی است و قابل بازگشت نیست.";
    if (!window.confirm(message)) return;
    void setStatus(row, "Returned");
  }

  const bySource = rows?.filter((r) => !sourceFilter || r.source === sourceFilter) ?? null;
  const visible =
    bySource?.filter((r) => !showCalendar || !dayFilter || r.dueDate?.slice(0, 10) === dayFilter) ?? null;
  const hasActiveFilters = Boolean(statusFilter || upcomingOnly || sourceFilter);

  return (
    <div>
      <h2 className="mb-1 text-xl font-extrabold tracking-tight text-(--ice)">فهرست چک‌ها</h2>
      <div className="mb-4.5 text-[12.5px] text-(--ice-3)">
        همهٔ چک‌ها در یک نگاه — چه وثیقهٔ صیادی باشند، چه در قبال اقساط دریافت شده باشند
      </div>

      <div className="mb-3 flex flex-wrap gap-2">
        <select
          value={sourceFilter}
          onChange={(e) => setSourceFilter(e.target.value as "" | "Collateral" | "Payment")}
          className={FILTER_SELECT}
        >
          <option value="">همهٔ انواع</option>
          <option value="Collateral">وثیقهٔ صیادی</option>
          <option value="Payment">چک دریافتی از اقساط</option>
        </select>
        <select
          value={statusFilter}
          onChange={(e) => setStatusFilter(e.target.value)}
          className={FILTER_SELECT}
        >
          <option value="">همهٔ وضعیت‌ها</option>
          {(["Held", "AtBank", "Cleared", "Bounced", "Returned"] as const).map((s) => (
            <option key={s} value={s}>
              {STATUS_LABEL[s]}
            </option>
          ))}
        </select>
        <button
          type="button"
          onClick={() => setUpcomingOnly((v) => !v)}
          className={`rounded-full px-3 py-1 text-[11.5px] font-semibold transition-colors ${
            upcomingOnly ? "bg-(--mint) text-(--on-mint)" : "border border-(--edge-2) text-(--ice-3) hover:bg-(--hov)"
          }`}
        >
          فقط پیشِ رو (۳۰ روز)
        </button>
        <button
          type="button"
          onClick={() => {
            setShowCalendar((v) => !v);
            setDayFilter(null);
          }}
          className={`rounded-full px-3 py-1 text-[11.5px] font-semibold transition-colors ${
            showCalendar ? "bg-(--mint) text-(--on-mint)" : "border border-(--edge-2) text-(--ice-3) hover:bg-(--hov)"
          }`}
        >
          تقویم سررسید
        </button>
        {hasActiveFilters && (
          <button
            type="button"
            onClick={() => {
              setSourceFilter("");
              setStatusFilter("");
              setUpcomingOnly(false);
            }}
            className="rounded-full px-3 py-1 text-[11.5px] text-(--ice-3) underline underline-offset-2 transition-colors hover:text-(--ice)"
          >
            پاک‌کردن فیلترها
          </button>
        )}
      </div>

      <ErrorBanner message={error} className="mb-4.5 text-[12.5px]" />

      {showCalendar && bySource && (
        <ChequeCalendar rows={bySource} selectedIso={dayFilter} onSelect={setDayFilter} />
      )}

      {visible !== null && <div className="mb-2 text-[11.5px] text-(--ice-3)">{fa(visible.length)} چک</div>}

      {visible === null ? (
        <div className="text-[12.5px] text-(--ice-3)">در حال بارگذاری…</div>
      ) : visible.length === 0 ? (
        <EmptyState
          icon={ReceiptIcon}
          title="چکی یافت نشد"
          description={
            hasActiveFilters
              ? "هیچ چکی با این فیلترها مطابقت ندارد. فیلترها را پاک کنید یا بازه را تغییر دهید."
              : "هنوز چیزی — نه وثیقهٔ صیادی و نه چک دریافتی — ثبت نشده است."
          }
          action={
            hasActiveFilters
              ? {
                  label: "پاک کردن فیلترها",
                  onClick: () => {
                    setSourceFilter("");
                    setStatusFilter("");
                    setUpcomingOnly(false);
                  },
                }
              : undefined
          }
        />
      ) : (
        <Table>
          <thead>
            <tr>
              {["نوع", "بیمه‌نامه", "بیمه‌گذار", "شمارهٔ چک", "شناسهٔ صیادی", "بانک", "مبلغ", "سررسید", "وضعیت", ""].map((h) => (
                <Th key={h}>{h}</Th>
              ))}
            </tr>
          </thead>
          <tbody>
            {visible.map((c) => (
              <Tr
                key={`${c.source}:${c.id}`}
                onClick={() => openQuick(c)}
              >
                <Td className="py-2.5 !text-[12.5px] text-(--ice-3)">{SOURCE_LABEL[c.source]}</Td>
                <Td className="py-2.5 font-semibold">{fa(c.policyNumber)}</Td>
                <Td className="py-2.5 text-(--ice-3)">{c.customerName}</Td>
                <Td ltr className="py-2.5 tabular-nums text-(--ice-3)">
                  {fa(c.chequeNumber ?? "—")}
                </Td>
                <Td ltr className="py-2.5 tabular-nums text-(--ice-3)">
                  {fa(c.sayadId ?? "—")}
                </Td>
                <Td className="py-2.5 text-(--ice-3)">{c.bankName || "—"}</Td>
                <Td className="py-2.5 font-bold">{money(c.amount)}</Td>
                <Td className="py-2.5">{c.dueDate ? toJalaliDisplay(c.dueDate) : "—"}</Td>
                <Td className="py-2.5">
                  <StatusBadge tone={STATUS_TONE[c.status]}>{STATUS_LABEL[c.status]}</StatusBadge>
                </Td>
                <Td className="py-2.5" onClick={(e) => e.stopPropagation()}>
                  <ChequeActions row={c} onChange={setStatus} onReturn={returnToCustomer} />
                </Td>
              </Tr>
            ))}
          </tbody>
        </Table>
      )}

      <SlideOver
        open={quickView !== null}
        onOpenChange={(open) => !open && closeQuick()}
        title={quickView ? `چک ${fa(quickView.chequeNumber ?? "")}`.trim() : ""}
        subtitle={quickView ? `${SOURCE_LABEL[quickView.source]} · ${quickView.customerName}` : undefined}
        actions={
          quickView ? (
            <StatusBadge tone={STATUS_TONE[quickView.status]}>{STATUS_LABEL[quickView.status]}</StatusBadge>
          ) : undefined
        }
        footer={
          quickView ? (
            <div className="flex flex-wrap items-center gap-2">
              <button
                type="button"
                onClick={() => {
                  const row = quickView;
                  closeQuick();
                  openTab({
                    navType: "policy-file",
                    page: "policy-file",
                    kind: "multi-record",
                    recordId: row.policyId,
                    title: row.policyNumber,
                    payload: { policyId: row.policyId },
                  });
                }}
                className="inline-flex items-center gap-1.5 rounded-(--r) border border-(--mint) bg-(--mint) px-3 py-1.5 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105"
              >
                <ArrowSquareOutIcon size={14} />
                باز کردن پروندهٔ بیمه‌نامه
              </button>
              <ChequeActions row={quickView} onChange={setStatus} onReturn={returnToCustomer} />
            </div>
          ) : undefined
        }
      >
        <ErrorBanner message={quickError} className="text-[12.5px]" />
        {!quickError && !quickDetail && <div className="text-[12.5px] text-(--ice-3)">در حال بارگذاری…</div>}
        {quickDetail && (
          <div className="space-y-4">
            <section>
              <h3 className="mb-1.5 text-[11.5px] font-semibold text-(--ice-3)">شکست مبلغ</h3>
              <div className="rounded-(--r) border border-(--edge) bg-(--slate) px-3">
                <AmountRow label="مبلغ چک" value={quickDetail.cheque.amount} strong />
                <AmountRow label="ماندهٔ قابل وصول" value={recoverable(quickDetail.cheque)} />
              </div>
              <div className="mt-1.5 text-[11.5px] leading-relaxed text-(--ice-3)">
                {quickDetail.cheque.status === "Cleared"
                  ? "این چک پاس شده است و مبلغ آن تسویه‌شده حساب می‌شود."
                  : quickDetail.cheque.status === "Bounced"
                    ? "این چک برگشت خورده است؛ مبلغ آن همچنان به‌عنوان بدهی باز است."
                    : quickDetail.cheque.status === "Returned"
                      ? "این چک به مشتری عودت داده شده است و دیگر قابل وصول نیست."
                      : "این چک هنوز وصول نشده است؛ مبلغ آن تا پاس‌شدن باز می‌ماند."}
              </div>
            </section>

            <section>
              <h3 className="mb-1.5 text-[11.5px] font-semibold text-(--ice-3)">مشخصات</h3>
              <div className="overflow-hidden rounded-(--r) border border-(--edge)">
                <MetaRow label="بیمه‌نامه" value={fa(quickDetail.cheque.policyNumber)} />
                <MetaRow label="بیمه‌گذار" value={quickDetail.cheque.customerName} />
                <MetaRow label="بانک" value={quickDetail.cheque.bankName || "—"} />
                <MetaRow
                  label="شمارهٔ چک"
                  value={quickDetail.cheque.chequeNumber ? fa(quickDetail.cheque.chequeNumber) : "—"}
                  ltr
                />
                <MetaRow
                  label="شناسهٔ صیادی"
                  value={quickDetail.cheque.sayadId ? fa(quickDetail.cheque.sayadId) : "—"}
                  ltr
                />
                <MetaRow
                  label="سررسید"
                  value={quickDetail.cheque.dueDate ? toJalaliDisplay(quickDetail.cheque.dueDate) : "—"}
                />
                {quickDetail.cheque.presenterName && (
                  <MetaRow label="ارائه‌دهنده" value={quickDetail.cheque.presenterName} />
                )}
                {quickDetail.cheque.cashBoxName && (
                  <MetaRow label="صندوق دریافت‌کننده" value={quickDetail.cheque.cashBoxName} />
                )}
              </div>
            </section>

            <section>
              <h3 className="mb-1.5 text-[11.5px] font-semibold text-(--ice-3)">تاریخچه</h3>
              {quickDetail.timeline.length === 0 ? (
                <div className="text-[12px] text-(--ice-3)">رویدادی برای این چک ثبت نشده است.</div>
              ) : (
                <div className="overflow-hidden rounded-(--r) border border-(--edge)">
                  {quickDetail.timeline.map((entry, idx) => (
                    <div key={idx} className="border-t border-(--edge) px-3 py-2 text-[12px] first:border-t-0">
                      <div className="text-(--ice-2)">{entry.description}</div>
                      <div className="mt-0.5 text-[11px] text-(--ice-3)">
                        {entry.actorDisplayName} · {toJalaliDateTimeDisplay(entry.occurredAt)}
                      </div>
                    </div>
                  ))}
                </div>
              )}
            </section>
          </div>
        )}
      </SlideOver>
    </div>
  );
}

/** Only the transitions this cheque's current status allows (AGENTS.md §1.3): the drawer and the
 * row show exactly the same set, so a status can never be "possible in the drawer but not in the
 * list". */
function ChequeActions({
  row,
  onChange,
  onReturn,
}: {
  row: UnifiedChequeRowDto;
  onChange: (row: UnifiedChequeRowDto, status: UnifiedChequeRowDto["status"]) => void;
  onReturn: (row: UnifiedChequeRowDto) => void;
}) {
  const open = row.status === "Held" || row.status === "AtBank";
  if (!open) return null;

  return (
    <div className="flex flex-wrap gap-1.5">
      {row.status === "Held" && (
        <button
          type="button"
          onClick={() => onChange(row, "AtBank")}
          className="rounded-(--r) border border-(--edge-2) px-2 py-1 text-[10.5px] text-(--ice-3) transition-colors hover:bg-(--hov)"
        >
          نزد بانک
        </button>
      )}
      <button
        type="button"
        onClick={() => onChange(row, "Cleared")}
        className="rounded-(--r) border border-(--mint) px-2 py-1 text-[10.5px] text-(--mint) transition-colors hover:bg-(--mint)/10"
      >
        پاس‌شد
      </button>
      <button
        type="button"
        onClick={() => onChange(row, "Bounced")}
        className="rounded-(--r) border border-(--ember) px-2 py-1 text-[10.5px] text-(--ember) transition-colors hover:bg-(--ember)/10"
      >
        برگشت خورد
      </button>
      <button
        type="button"
        onClick={() => onReturn(row)}
        className="rounded-(--r) border border-(--edge-2) px-2 py-1 text-[10.5px] text-(--ice-2) transition-colors hover:bg-(--hov)"
      >
        عودت به مشتری
      </button>
    </div>
  );
}

/** What is still collectible on this cheque — cleared and returned cheques owe nothing; everything
 * else still carries its full face value until the bank settles it. */
function recoverable(row: UnifiedChequeRowDto): number {
  return row.status === "Cleared" || row.status === "Returned" ? 0 : row.amount;
}

function AmountRow({ label, value, strong = false }: { label: string; value: number; strong?: boolean }) {
  return (
    <div className="flex items-center justify-between gap-3 border-b border-(--edge) py-1.5 last:border-b-0">
      <span className="text-[12px] text-(--ice-3)">{label}</span>
      <span className={`tabular-nums text-[13px] ${strong ? "font-bold text-(--ice)" : "text-(--ice-2)"}`}>
        {money(value)}
      </span>
    </div>
  );
}

function MetaRow({ label, value, ltr = false }: { label: string; value: string; ltr?: boolean }) {
  return (
    <div className="flex items-center justify-between gap-3 border-b border-(--edge) px-3 py-2 text-[12px] last:border-b-0">
      <span className="text-(--ice-3)">{label}</span>
      <span className="tabular-nums text-(--ice-2)" dir={ltr ? "ltr" : undefined}>
        {value}
      </span>
    </div>
  );
}
