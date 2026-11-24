import { useCallback, useEffect, useState } from "react";
import { useTabsStore } from "../../app/store/tabsStore";
import { useTabKey } from "../shell/TabContext";
import { useLiveReload } from "../shell/useLiveReload";
import { api, ApiError } from "../../lib/api";
import { fa, money } from "../../lib/persian";
import { toJalaliDisplay } from "../../lib/jalali";
import { StatusBadge } from "../../components/StatusBadge";
import { Table, Td, Th, Tr } from "../../components/Table";
import { EmptyState } from "../../components/EmptyState";
import { FILTER_SELECT } from "../../components/form";
import { ReceiptIcon } from "@phosphor-icons/react";
import { ChequeCalendar } from "./ChequeCalendar";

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

  async function setStatus(row: UnifiedChequeRowDto, status: UnifiedChequeRowDto["status"]) {
    setError(null);
    const path = row.source === "Collateral" ? "/collateral" : "/payment-cheques";
    try {
      await api.put(`${path}/${row.id}/status`, { status });
      reload();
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

      {error && (
        <div className="mb-4.5 rounded-(--r) border border-(--ember)/30 bg-(--ember)/10 px-3 py-2 text-[12.5px] text-(--ember)">
          {error}
        </div>
      )}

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
                onClick={() =>
                  openTab({
                    navType: "policy-file",
                    page: "policy-file",
                    kind: "multi-record",
                    recordId: c.policyId,
                    title: c.policyNumber,
                    payload: { policyId: c.policyId },
                  })
                }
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
                  <div className="flex gap-1.5">
                    {c.status === "Held" && (
                      <button
                        type="button"
                        onClick={() => setStatus(c, "AtBank")}
                        className="rounded-(--r) border border-(--edge-2) px-2 py-1 text-[10.5px] text-(--ice-3) transition-colors hover:bg-(--hov)"
                      >
                        نزد بانک
                      </button>
                    )}
                    {(c.status === "Held" || c.status === "AtBank") && (
                      <>
                        <button
                          type="button"
                          onClick={() => setStatus(c, "Cleared")}
                          className="rounded-(--r) border border-(--mint) px-2 py-1 text-[10.5px] text-(--mint) transition-colors hover:bg-(--mint)/10"
                        >
                          پاس‌شد
                        </button>
                        <button
                          type="button"
                          onClick={() => setStatus(c, "Bounced")}
                          className="rounded-(--r) border border-(--ember) px-2 py-1 text-[10.5px] text-(--ember) transition-colors hover:bg-(--ember)/10"
                        >
                          برگشت خورد
                        </button>
                        <button
                          type="button"
                          onClick={() => returnToCustomer(c)}
                          className="rounded-(--r) border border-(--edge-2) px-2 py-1 text-[10.5px] text-(--ice-2) transition-colors hover:bg-(--hov)"
                        >
                          عودت به مشتری
                        </button>
                      </>
                    )}
                  </div>
                </Td>
              </Tr>
            ))}
          </tbody>
        </Table>
      )}
    </div>
  );
}
