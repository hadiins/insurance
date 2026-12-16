import { useCallback, useEffect, useRef, useState } from "react";
import { useTabsStore } from "../../app/store/tabsStore";
import { useTabKey } from "../shell/TabContext";
import { useDraftState } from "../shell/useDraftState";
import { useLiveReload } from "../shell/useLiveReload";
import { api, ApiError, errorMessage } from "../../lib/api";
import { fa, money } from "../../lib/persian";
import { toJalaliDisplay, todayIsoLocal } from "../../lib/jalali";
import { JalaliDateField } from "../../components/JalaliDateField";
import { EmptyState } from "../../components/EmptyState";
import { StatusBadge } from "../../components/StatusBadge";
import { Table, Td, Th, Tr } from "../../components/Table";
import { FILTER_SELECT } from "../../components/form";
import { SavedViewsBar } from "../../components/SavedViewsBar";
import { SlideOver } from "../../components/SlideOver";
import { useSavedViews } from "../../lib/savedViews";
import { RecordPaymentDialog } from "../today/RecordPaymentDialog";
import { EditInstallmentDialog, type EditInstallmentTarget } from "./EditInstallmentDialog";
import { ReceiptIcon, WarningIcon } from "@phosphor-icons/react";
import { ErrorBanner } from "../../components/ErrorState";

interface WorklistFilterPayload {
  overdueOnly?: boolean;
  status?: string;
}

interface InstallmentWorklistRowDto {
  installmentId: string;
  policyId: string;
  policyNumber: string;
  customerFullName: string;
  customerMobile: string | null;
  seqNo: number;
  dueDate: string;
  settlementDeadline: string;
  amount: number;
  paidAmount: number;
  balance: number;
  status: string;
  urgency: "Overdue" | "Critical" | "Warning" | "Upcoming" | "Future";
}

interface InstallmentUrgencyCountDto {
  urgency: "Overdue" | "Critical" | "Warning" | "Upcoming" | "Future";
  count: number;
  balance: number;
}

interface InstallmentCountsDto {
  total: number;
  totalBalance: number;
  buckets: InstallmentUrgencyCountDto[];
}

const URGENCY_LABEL: Record<InstallmentWorklistRowDto["urgency"], string> = {
  Overdue: "معوق",
  Critical: "بحرانی",
  Warning: "هشدار",
  Upcoming: "سررسید نزدیک",
  Future: "آینده",
};

const URGENCY_TONE: Record<InstallmentWorklistRowDto["urgency"], "mint" | "ember" | "amber" | "neutral"> = {
  Overdue: "ember",
  Critical: "ember",
  Warning: "amber",
  Upcoming: "mint",
  Future: "neutral",
};

const URGENCY_CHIP_ORDER: InstallmentWorklistRowDto["urgency"][] = ["Overdue", "Critical", "Warning", "Upcoming", "Future"];

const STATUS_OPTIONS: { value: string; label: string }[] = [
  { value: "", label: "همهٔ وضعیت‌ها" },
  { value: "Unpaid", label: "پرداخت‌نشده" },
  { value: "Partial", label: "پرداخت جزئی (تسویه‌های جزئی)" },
  { value: "Settled", label: "تسویه‌شده" },
];

interface WorklistFilters {
  urgency: string;
  status: string;
  from: string;
  to: string;
  search: string;
}

export function InstallmentsWorklistPage() {
  const tabKey = useTabKey();
  const tab = useTabsStore((s) => s.tabs.find((t) => t.key === tabKey));
  const openTab = useTabsStore((s) => s.openTab);
  const initial = (tab?.payload as WorklistFilterPayload | undefined) ?? {};

  const [rows, setRows] = useState<InstallmentWorklistRowDto[] | null>(null);
  const [counts, setCounts] = useState<InstallmentCountsDto | null>(null);
  const { views, save: saveView, remove: removeView } = useSavedViews<{
    urgency: string;
    status: string;
    from: string;
    to: string;
  }>("installments-worklist");
  const [selected, setSelected] = useState<Set<string>>(new Set());
  const [bulkOpen, setBulkOpen] = useState(false);
  const [activeRow, setActiveRow] = useState(0);
  const rowRefs = useRef<(HTMLTableRowElement | null)[]>([]);
  const [payingRow, setPayingRow] = useState<InstallmentWorklistRowDto | null>(null);
  const [editingRow, setEditingRow] = useState<EditInstallmentTarget | null>(null);
  const [error, setError] = useState<string | null>(null);

  function toggleSelect(installmentId: string) {
    setSelected((current) => {
      const next = new Set(current);
      if (next.has(installmentId)) next.delete(installmentId);
      else next.add(installmentId);
      return next;
    });
  }

  // A settled row has nothing to collect — offering it would only produce a rejected zero-amount batch item.
  const selectableRows = (rows ?? []).filter((r) => r.balance > 0);
  const selectedRows = selectableRows.filter((r) => selected.has(r.installmentId));
  const selectedTotal = selectedRows.reduce((sum, r) => sum + r.balance, 0);

  const [filters, setFilters] = useDraftState<WorklistFilters>("worklist-filters", {
    urgency: initial.overdueOnly ? "Overdue" : "",
    status: initial.status ?? "",
    from: "",
    to: "",
    search: "",
  });

  const reload = useCallback(() => {
    const params = new URLSearchParams();
    if (filters.urgency) params.set("urgency", filters.urgency);
    if (filters.status) params.set("status", filters.status);
    if (filters.from) params.set("from", filters.from);
    if (filters.to) params.set("to", filters.to);
    if (filters.search.trim()) params.set("search", filters.search.trim());
    api
      .get<InstallmentWorklistRowDto[]>(`/installments?${params.toString()}`)
      .then((data) => {
        setRows(data);
        setError(null);
      })
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در بارگذاری فهرست"));
    api
      .get<InstallmentCountsDto>("/installments/counts")
      .then(setCounts)
      .catch((err) => setError(errorMessage(err, "بارگذاری شمار اقساط ناموفق بود.")));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [filters]);

  useEffect(() => {
    reload();
  }, [reload]);

  useLiveReload(reload);

  // A fresh result set starts at the first row; keeping the old index could point past the end.
  useEffect(() => {
    setActiveRow(0);
  }, [rows]);

  function openPolicy(r: InstallmentWorklistRowDto) {
    openTab({
      navType: "policy-file",
      page: "policy-file",
      kind: "multi-record",
      recordId: r.policyId,
      title: r.policyNumber,
      payload: { policyId: r.policyId },
    });
  }

  function focusRow(index: number) {
    if (!rows || rows.length === 0) return;
    const next = Math.max(0, Math.min(index, rows.length - 1));
    setActiveRow(next);
    rowRefs.current[next]?.focus();
  }

  function editRow(r: InstallmentWorklistRowDto) {
    setEditingRow({
      installmentId: r.installmentId,
      seqNo: r.seqNo,
      dueDate: r.dueDate,
      amount: r.amount,
      status: r.status,
    });
  }

  /** Keyboard-first table (AGENTS.md §1.4): arrows move the focused row, Enter opens the policy,
   * P records a payment, E edits, Home/End jump to the edges. Shortcuts only fire when the row
   * itself is focused, so typing inside the row's buttons never triggers them. */
  function onRowKeyDown(e: React.KeyboardEvent<HTMLTableRowElement>, index: number, r: InstallmentWorklistRowDto) {
    if (e.target !== e.currentTarget) return;
    if (e.key === "ArrowDown") {
      e.preventDefault();
      focusRow(index + 1);
    } else if (e.key === "ArrowUp") {
      e.preventDefault();
      focusRow(index - 1);
    } else if (e.key === "Home") {
      e.preventDefault();
      focusRow(0);
    } else if (e.key === "End") {
      e.preventDefault();
      focusRow((rows?.length ?? 1) - 1);
    } else if (e.key === "Enter") {
      e.preventDefault();
      openPolicy(r);
    } else if (e.key === "p" || e.key === "P") {
      e.preventDefault();
      setPayingRow(r);
    } else if ((e.key === "e" || e.key === "E") && r.status !== "Settled") {
      e.preventDefault();
      editRow(r);
    }
  }

  const hasActiveFilters = filters.urgency || filters.status || filters.from || filters.to || filters.search.trim();
  const bucketCount = (u: InstallmentWorklistRowDto["urgency"]) =>
    counts?.buckets.find((b) => b.urgency === u)?.count ?? 0;
  const overdueBucket = counts?.buckets.find((b) => b.urgency === "Overdue");

  return (
    <div>
      <h2 className="mb-1 text-xl font-extrabold tracking-tight text-(--ice)">فهرست اقساط</h2>
      <div className="mb-4.5 text-[12.5px] text-(--ice-3)">مرتب‌شده بر اساس تاریخ سررسید</div>

      {overdueBucket && overdueBucket.count > 0 && filters.urgency !== "Overdue" && (
        <div
          onClick={() => setFilters({ ...filters, urgency: "Overdue" })}
          className="mb-4.5 flex cursor-pointer items-center gap-3 rounded-(--r) border border-(--ember)/25 bg-(--ember)/8 px-3.5 py-2.5 transition-colors hover:bg-(--ember)/12"
        >
          <WarningIcon size={16} weight="fill" className="shrink-0 text-(--ember)" />
          <div className="flex-1 text-[12.5px] text-(--ice-2)">
            <b className="font-bold text-(--ember)">{fa(overdueBucket.count)} قسط معوق</b> با ماندهٔ باز{" "}
            <b className="font-bold text-(--ember)">{money(overdueBucket.balance)}</b> تومان — مهلت تسویه به بیمه‌گر گذشته است.
          </div>
          <span className="text-[11.5px] text-(--ice-3)">مشاهدهٔ معوق‌ها ←</span>
        </div>
      )}

      <div className="mb-3 flex flex-wrap items-center gap-2">
        <button
          type="button"
          onClick={() => setFilters({ ...filters, urgency: "" })}
          className={`rounded-(--r) border px-3 py-1.5 text-[12.5px] font-semibold transition-colors ${
            !filters.urgency
              ? "border-(--mint) bg-(--mint) text-(--on-mint)"
              : "border-(--edge-2) bg-(--btn-bg) text-(--ice-2) hover:bg-(--btn-hov)"
          }`}
        >
          همه {counts !== null && <span className="ms-1 opacity-80">{fa(counts.total)}</span>}
        </button>
        {URGENCY_CHIP_ORDER.map((u) => {
          const active = filters.urgency === u;
          const count = bucketCount(u);
          const hot = u === "Overdue" || u === "Critical";
          return (
            <button
              key={u}
              type="button"
              onClick={() => setFilters({ ...filters, urgency: active ? "" : u })}
              className={`rounded-(--r) border px-3 py-1.5 text-[12.5px] font-semibold transition-colors ${
                active
                  ? "border-(--mint) bg-(--mint) text-(--on-mint)"
                  : hot && count > 0
                    ? "border-(--ember)/35 bg-(--ember)/8 text-(--ember) hover:bg-(--ember)/14"
                    : "border-(--edge-2) bg-(--btn-bg) text-(--ice-2) hover:bg-(--btn-hov)"
              }`}
            >
              {URGENCY_LABEL[u]}
              {count > 0 && <span className="ms-1 opacity-80">{fa(count)}</span>}
            </button>
          );
        })}
      </div>

      <div className="mb-4.5 flex flex-wrap items-end gap-2.5">
        <select
          value={filters.status}
          onChange={(e) => setFilters({ ...filters, status: e.target.value })}
          className={FILTER_SELECT}
        >
          {STATUS_OPTIONS.map((o) => (
            <option key={o.value} value={o.value}>
              {o.label}
            </option>
          ))}
        </select>
        <div>
          <div className="mb-1 text-[10.5px] text-(--ice-3)">از تاریخ سررسید</div>
          <JalaliDateField
            value={filters.from}
            onChange={(iso) => setFilters({ ...filters, from: iso })}
            className="w-36"
          />
        </div>
        <div>
          <div className="mb-1 text-[10.5px] text-(--ice-3)">تا تاریخ سررسید</div>
          <JalaliDateField
            value={filters.to}
            onChange={(iso) => setFilters({ ...filters, to: iso })}
            className="w-36"
          />
        </div>
        <div className="grow basis-48">
          <div className="mb-1 text-[10.5px] text-(--ice-3)">جستجو</div>
          <input
            value={filters.search}
            onChange={(e) => setFilters({ ...filters, search: e.target.value })}
            placeholder="شمارهٔ بیمه‌نامه، نام، موبایل، کد ملی، پلاک"
            className={`w-full ${FILTER_SELECT}`}
          />
        </div>
        {hasActiveFilters && (
          <button
            type="button"
            onClick={() =>
              setFilters({ urgency: "", status: "", from: "", to: "", search: "" })
            }
            className="pb-0.5 text-[11.5px] text-(--ice-3) hover:text-(--ice)"
          >
            پاک کردن فیلترها
          </button>
        )}
      </div>

      <SavedViewsBar
        views={views}
        onApply={(v) =>
          setFilters({ ...filters, urgency: v.urgency, status: v.status, from: v.from, to: v.to })
        }
        onSave={(name) =>
          saveView(name, { urgency: filters.urgency, status: filters.status, from: filters.from, to: filters.to })
        }
        onRemove={removeView}
      />

      <ErrorBanner message={error} className="mb-4.5 text-[12.5px]" />

      {!error && rows === null && <div className="text-[12.5px] text-(--ice-3)">در حال بارگذاری…</div>}

      {!error && rows !== null && (
        <>
          {selectedRows.length > 0 && (
            <div className="mb-3 flex flex-wrap items-center justify-between gap-2 rounded-(--r) border border-(--mint)/40 bg-(--mint)/8 px-3 py-2">
              <span className="text-[12.5px] text-(--ice-2)">
                {fa(selectedRows.length)} قسط انتخاب شده — جمع مانده{" "}
                <b className="tabular-nums font-bold text-(--ice)">{money(selectedTotal)}</b> تومان
              </span>
              <div className="flex gap-2">
                <button
                  type="button"
                  onClick={() => setSelected(new Set())}
                  className="rounded-(--r) border border-(--edge-2) px-2.5 py-1 text-[11.5px] text-(--ice-2) hover:bg-(--hov)"
                >
                  لغو انتخاب
                </button>
                <button
                  type="button"
                  onClick={() => setBulkOpen(true)}
                  className="rounded-(--r) border border-(--mint) bg-(--mint) px-2.5 py-1 text-[11.5px] font-semibold text-(--on-mint) hover:brightness-105"
                >
                  ثبت دریافت گروهی
                </button>
              </div>
            </div>
          )}

          <div className="mb-2 flex flex-wrap items-center justify-between gap-2 text-[11.5px] text-(--ice-3)">
            <span>{fa(rows.length)} قسط</span>
            <span>
              حرکت با ↑ ↓ · Enter باز کردن پرونده · P ثبت پرداخت · E ویرایش
            </span>
          </div>
          {rows.length === 0 ? (
            <EmptyState
              icon={ReceiptIcon}
              title="موردی یافت نشد"
              description={
                hasActiveFilters
                  ? "هیچ قسطی با این فیلترها مطابقت ندارد. فیلترها را پاک کنید یا بازهٔ تاریخ را تغییر دهید."
                  : "هنوز قسط بازِ تسویه‌نشده‌ای وجود ندارد — همه‌چیز تسویه شده است."
              }
              action={
                hasActiveFilters
                  ? { label: "پاک کردن فیلترها", onClick: () => setFilters({ urgency: "", status: "", from: "", to: "", search: "" }) }
                  : undefined
              }
            />
          ) : (
            <Table>
              <thead>
                <tr>
                  <Th className="w-8">
                    <input
                      type="checkbox"
                      aria-label="انتخاب همهٔ اقساط این فهرست"
                      checked={selectableRows.length > 0 && selectedRows.length === selectableRows.length}
                      onChange={(e) =>
                        setSelected(e.target.checked ? new Set(selectableRows.map((r) => r.installmentId)) : new Set())
                      }
                    />
                  </Th>
                  {["بیمه‌نامه", "بیمه‌گذار", "موبایل", "قسط", "سررسید", "وضعیت", "مانده", ""].map((h) => (
                    <Th key={h}>{h}</Th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {rows.map((r, index) => (
                  <Tr
                    key={r.installmentId}
                    rowRef={(el) => {
                      rowRefs.current[index] = el;
                    }}
                    tabIndex={index === activeRow ? 0 : -1}
                    active={index === activeRow}
                    onKeyDown={(e) => onRowKeyDown(e, index, r)}
                    onClick={() => openPolicy(r)}
                  >
                    <Td className="py-2.75" onClick={(e) => e.stopPropagation()}>
                      <input
                        type="checkbox"
                        aria-label={`انتخاب قسط ${fa(r.seqNo)} بیمه‌نامهٔ ${r.policyNumber}`}
                        checked={selected.has(r.installmentId)}
                        disabled={r.balance <= 0}
                        onChange={() => toggleSelect(r.installmentId)}
                      />
                    </Td>
                    <Td className="py-2.75 font-semibold">{r.policyNumber}</Td>
                    <Td className="py-2.75 text-(--ice-3)">{r.customerFullName}</Td>
                    <Td className="py-2.75 tabular-nums text-(--ice-3)" ltr>
                      {r.customerMobile ? fa(r.customerMobile) : "—"}
                    </Td>
                    <Td className="py-2.75">{fa(r.seqNo)}</Td>
                    <Td className="py-2.75">{toJalaliDisplay(r.dueDate)}</Td>
                    <Td className="py-2.75">
                      <StatusBadge tone={URGENCY_TONE[r.urgency]}>{URGENCY_LABEL[r.urgency]}</StatusBadge>
                    </Td>
                    <Td className="py-2.75 font-bold">{money(r.balance)}</Td>
                    <Td className="py-2.75">
                      <div className="flex gap-1.5">
                        <button
                          type="button"
                          onClick={(e) => {
                            e.stopPropagation();
                            setPayingRow(r);
                          }}
                          className="rounded-(--r) border border-(--mint) bg-(--mint) px-2.5 py-1 text-[11.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105"
                        >
                          ثبت پرداخت
                        </button>
                        {r.status !== "Settled" && (
                          <button
                            type="button"
                            onClick={(e) => {
                              e.stopPropagation();
                              editRow(r);
                            }}
                            className="rounded-(--r) border border-(--edge-2) px-2.5 py-1 text-[11.5px] text-(--ice-2) transition-colors hover:bg-(--hov)"
                          >
                            ویرایش
                          </button>
                        )}
                      </div>
                    </Td>
                  </Tr>
                ))}
              </tbody>
            </Table>
          )}
        </>
      )}

      {payingRow && (
        <RecordPaymentDialog
          installmentId={payingRow.installmentId}
          customerFullName={payingRow.customerFullName}
          suggestedAmount={payingRow.balance}
          onClose={() => setPayingRow(null)}
          onRecorded={reload}
        />
      )}

      {bulkOpen && (
        <BulkReceiptDialog
          rows={selectedRows}
          onClose={() => setBulkOpen(false)}
          onDone={() => {
            setSelected(new Set());
            setBulkOpen(false);
            reload();
          }}
        />
      )}

      {editingRow && (
        <EditInstallmentDialog
          target={editingRow}
          onClose={() => setEditingRow(null)}
          onSaved={reload}
        />
      )}
    </div>
  );
}

interface BulkCashBoxDto {
  id: string;
  name: string;
  isActive: boolean;
}

interface BulkBankAccountDto {
  id: string;
  bankName: string;
  accountNumber: string;
  isActive: boolean;
}

interface BatchPaymentResultItemDto {
  installmentIdHint: string;
  result: { paymentId: string } | null;
  error: string | null;
}

/** Gathers one date/method and posts every selected installment to the existing `/payments/batch`
 * endpoint — one payment per installment, each for its full remaining balance. The server's own
 * dedupe (InstallmentIdHint + PaidOn + Amount) makes a double submit harmless. */
function BulkReceiptDialog({
  rows,
  onClose,
  onDone,
}: {
  rows: InstallmentWorklistRowDto[];
  onClose: () => void;
  onDone: () => void;
}) {
  const [paidOn, setPaidOn] = useState(todayIsoLocal());
  const [methodType, setMethodType] = useState<"Cash" | "BankTransfer">("Cash");
  const [cashBoxes, setCashBoxes] = useState<BulkCashBoxDto[]>([]);
  const [bankAccounts, setBankAccounts] = useState<BulkBankAccountDto[]>([]);
  const [cashBoxId, setCashBoxId] = useState("");
  const [bankAccountId, setBankAccountId] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    api
      .get<BulkCashBoxDto[]>("/settings/cash-and-bank/cash-boxes")
      .then((list) => {
        setCashBoxes(list);
        const active = list.filter((c) => c.isActive);
        if (active.length === 1) setCashBoxId(active[0].id);
      })
      .catch((err) => setError(errorMessage(err, "بارگذاری فهرست صندوق‌ها ناموفق بود.")));
    api
      .get<BulkBankAccountDto[]>("/settings/cash-and-bank/bank-accounts")
      .then((list) => {
        setBankAccounts(list);
        const active = list.filter((b) => b.isActive);
        if (active.length === 1) setBankAccountId(active[0].id);
      })
      .catch((err) => setError(errorMessage(err, "بارگذاری فهرست حساب‌های بانکی ناموفق بود.")));
  }, []);

  const total = rows.reduce((sum, r) => sum + r.balance, 0);

  async function submit() {
    if (methodType === "Cash" && !cashBoxId) {
      setError("صندوق دریافت را انتخاب کنید.");
      return;
    }
    if (methodType === "BankTransfer" && !bankAccountId) {
      setError("حساب بانکی مقصد را انتخاب کنید.");
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const method = methodType === "Cash" ? "نقدی" : "واریز بانکی";
      const results = await api.post<BatchPaymentResultItemDto[]>(
        "/payments/batch",
        rows.map((r) => ({
          installmentIdHint: r.installmentId,
          amount: r.balance,
          paidOn,
          method,
          referenceNo: null,
          methodType,
          cashBoxId: methodType === "Cash" ? cashBoxId : null,
          bankAccountId: methodType === "BankTransfer" ? bankAccountId : null,
          // Server default allocation is oldest-first across the whole customer, which could pay a
          // sibling policy instead of the row the operator selected. Pin this exact installment.
          allocations: [{ installmentId: r.installmentId, amount: r.balance }],
        })),
      );
      const failed = results.filter((r) => r.error);
      if (failed.length === 0) {
        onDone();
        return;
      }
      setError(
        `${fa(results.length - failed.length)} پرداخت ثبت شد؛ ${fa(failed.length)} مورد ناموفق: ${failed[0].error ?? ""}`,
      );
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "ثبت دریافت گروهی ناموفق بود.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <SlideOver
      open
      onOpenChange={(open) => !open && !busy && onClose()}
      title="ثبت دریافت گروهی"
      subtitle={`${fa(rows.length)} قسط انتخاب‌شده`}
      footer={
        <div className="flex justify-between gap-2">
          <button
            type="button"
            onClick={onClose}
            disabled={busy}
            className="rounded-(--r) border border-(--edge-2) px-4 py-2 text-[12.5px] font-semibold text-(--ice-2) disabled:opacity-50"
          >
            انصراف
          </button>
          <button
            type="button"
            onClick={() => void submit()}
            disabled={busy || rows.length === 0}
            className="rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105 disabled:cursor-not-allowed disabled:opacity-50"
          >
            {busy ? "در حال ثبت…" : `ثبت ${fa(rows.length)} پرداخت`}
          </button>
        </div>
      }
    >
      <ErrorBanner message={error} className="mb-3 text-[12px]" />

      <div className="space-y-3">
        <div>
          <div className="mb-1 text-[11px] text-(--ice-3)">تاریخ دریافت</div>
          <JalaliDateField value={paidOn} onChange={setPaidOn} className="w-full" />
        </div>
        <div>
          <div className="mb-1 text-[11px] text-(--ice-3)">روش دریافت</div>
          <select
            value={methodType}
            onChange={(e) => setMethodType(e.target.value as "Cash" | "BankTransfer")}
            className={`w-full ${FILTER_SELECT}`}
          >
            <option value="Cash">نقدی (صندوق)</option>
            <option value="BankTransfer">واریز بانکی</option>
          </select>
        </div>
        {methodType === "Cash" ? (
          <div>
            <div className="mb-1 text-[11px] text-(--ice-3)">صندوق</div>
            <select value={cashBoxId} onChange={(e) => setCashBoxId(e.target.value)} className={`w-full ${FILTER_SELECT}`}>
              <option value="">انتخاب صندوق…</option>
              {cashBoxes.filter((c) => c.isActive).map((c) => (
                <option key={c.id} value={c.id}>{c.name}</option>
              ))}
            </select>
          </div>
        ) : (
          <div>
            <div className="mb-1 text-[11px] text-(--ice-3)">حساب بانکی</div>
            <select value={bankAccountId} onChange={(e) => setBankAccountId(e.target.value)} className={`w-full ${FILTER_SELECT}`}>
              <option value="">انتخاب حساب…</option>
              {bankAccounts.filter((b) => b.isActive).map((b) => (
                <option key={b.id} value={b.id}>{b.bankName} — {b.accountNumber}</option>
              ))}
            </select>
          </div>
        )}

        <div className="rounded-(--r) border border-(--edge) bg-(--slate) px-3 py-1.5">
          {rows.map((r) => (
            <div key={r.installmentId} className="flex items-center justify-between border-b border-(--edge) py-1.5 text-[12px] last:border-b-0">
              <span className="text-(--ice-3)">
                {r.policyNumber} · قسط {fa(r.seqNo)} · {r.customerFullName}
              </span>
              <span className="tabular-nums font-semibold text-(--ice)">{money(r.balance)}</span>
            </div>
          ))}
        </div>

        <div className="flex items-center justify-between rounded-(--r) border border-(--mint)/40 bg-(--mint)/10 px-3 py-2">
          <span className="text-[12.5px] font-semibold text-(--mint)">جمع دریافتی</span>
          <span className="tabular-nums text-[15px] font-extrabold text-(--mint)">{money(total)} تومان</span>
        </div>
        <div className="text-[11.5px] text-(--ice-3)">
          برای هر قسط یک پرداخت کامل به مبلغ مانده ثبت می‌شود؛ تکراری‌ها در سرور به‌صورت idempotent
          نادیده گرفته می‌شوند.
        </div>
      </div>
    </SlideOver>
  );
}
