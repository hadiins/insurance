import { useCallback, useEffect, useState } from "react";
import { useTabsStore } from "../../app/store/tabsStore";
import { useTabKey } from "../shell/TabContext";
import { useDraftState } from "../shell/useDraftState";
import { useLiveReload } from "../shell/useLiveReload";
import { api, ApiError } from "../../lib/api";
import { fa, money } from "../../lib/persian";
import { StatusBadge } from "../../components/StatusBadge";
import { EmptyState } from "../../components/EmptyState";
import { Table, Td, Th, Tr } from "../../components/Table";
import { FILTER_SELECT } from "../../components/form";
import { SlideOver } from "../../components/SlideOver";
import { SavedViewsBar } from "../../components/SavedViewsBar";
import { useSavedViews } from "../../lib/savedViews";
import { toJalaliDateTimeDisplay, toJalaliDisplay } from "../../lib/jalali";
import { EyeIcon, FileTextIcon, ArrowSquareOutIcon } from "@phosphor-icons/react";
import { ErrorBanner } from "../../components/ErrorState";

interface PolicyListFilterPayload {
  status?: string;
  isInstallment?: boolean;
}

interface PolicyListItemDto {
  id: string;
  policyNumber: string;
  customerFullName: string;
  insuranceLineNameFa: string;
  status: "Active" | "Settled" | "Cancelled" | "PendingConfirmation";
  isInstallment: boolean;
  totalReceivable: number;
  balance: number;
  issueDate: string;
}

const STATUS_LABEL: Record<PolicyListItemDto["status"], string> = {
  Active: "فعال",
  Settled: "تسویه‌شده",
  Cancelled: "باطل‌شده",
  PendingConfirmation: "در انتظار تأیید",
};

const STATUS_TONE: Record<PolicyListItemDto["status"], "mint" | "moss" | "amber" | "ember"> = {
  Active: "mint",
  Settled: "moss",
  Cancelled: "ember",
  PendingConfirmation: "amber",
};

interface PolicyQuickFileDto {
  policyNumber: string;
  customerFullName: string;
  insuranceLineNameFa: string;
  status: string;
  netPremium: number;
  levies: number;
  vatAmount: number;
  serviceFee: number;
  totalReceivable: number;
  downPayment: number;
  downPaymentReceived: boolean;
  marketerFullName: string | null;
  installments: {
    id: string;
    seqNo: number;
    dueDate: string;
    amount: number;
    paidAmount: number;
    balance: number;
    status: string;
  }[];
  timeline: { actorDisplayName: string; occurredAt: string; description: string }[];
}

const STATUS_OPTIONS: { value: string; label: string }[] = [
  { value: "", label: "همهٔ وضعیت‌ها" },
  { value: "Active", label: "فعال" },
  { value: "Settled", label: "تسویه‌شده" },
  { value: "Cancelled", label: "باطل‌شده" },
  { value: "PendingConfirmation", label: "در انتظار تأیید مشتری" },
];

const INSTALLMENT_OPTIONS: { value: string; label: string }[] = [
  { value: "", label: "همه" },
  { value: "true", label: "فقط اقساطی" },
  { value: "false", label: "فقط غیراقساطی" },
];

export function PoliciesListPage() {
  const tabKey = useTabKey();
  const tab = useTabsStore((s) => s.tabs.find((t) => t.key === tabKey));
  const openTab = useTabsStore((s) => s.openTab);
  const initial = (tab?.payload as PolicyListFilterPayload | undefined) ?? {};

  const [filters, setFilters] = useDraftState<{ search: string; status: string; installment: string }>(
    "list-filters",
    {
      search: "",
      status: initial.status ?? "",
      installment: initial.isInstallment ? "true" : "",
    },
  );
  const search = filters.search;
  const status = filters.status;
  const installmentFilter = filters.installment;
  const [items, setItems] = useState<PolicyListItemDto[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const { views, save: saveView, remove: removeView } = useSavedViews<{ status: string; installment: string }>(
    "policies-list",
  );
  const [quickView, setQuickView] = useState<PolicyListItemDto | null>(null);
  const [quickFile, setQuickFile] = useState<PolicyQuickFileDto | null>(null);
  const [quickError, setQuickError] = useState<string | null>(null);
  const quickId = quickView?.id ?? null;

  function reload() {
    const params = new URLSearchParams();
    if (search.trim()) params.set("search", search.trim());
    if (status) params.set("status", status);
    if (installmentFilter) params.set("isInstallment", installmentFilter);
    api
      .get<PolicyListItemDto[]>(`/policies?${params.toString()}`)
      .then((data) => {
        setItems(data);
        setError(null);
      })
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در بارگذاری فهرست"));
  }

  useEffect(() => {
    const handle = setTimeout(reload, 250);
    return () => clearTimeout(handle);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [search, status, installmentFilter]);

  useLiveReload(reload);

  function openPolicy(p: PolicyListItemDto) {
    openTab({
      navType: "policy-file",
      page: "policy-file",
      kind: "multi-record",
      recordId: p.id,
      title: p.policyNumber,
      payload: { policyId: p.id },
    });
  }

  async function confirm(id: string) {
    setError(null);
    try {
      await api.put(`/policies/${id}/confirm`, {});
      reload();
      if (quickId === id) loadQuickFile();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "تأیید ناموفق بود.");
    }
  }

  const loadQuickFile = useCallback(() => {
    if (!quickId) return;
    api
      .get<PolicyQuickFileDto>(`/policies/${quickId}/file`)
      .then((data) => {
        setQuickFile(data);
        setQuickError(null);
      })
      .catch((err) =>
        setQuickError(err instanceof ApiError ? err.message : "خطا در بارگذاری جزئیات بیمه‌نامه"),
      );
  }, [quickId]);

  useEffect(() => {
    setQuickFile(null);
    setQuickError(null);
    loadQuickFile();
  }, [loadQuickFile]);

  useLiveReload(loadQuickFile);

  function closeQuickView() {
    setQuickView(null);
    setQuickFile(null);
    setQuickError(null);
  }

  const settledInstallments = quickFile?.installments.filter((i) => i.balance <= 0).length ?? 0;
  const nextInstallment = quickFile?.installments.find((i) => i.balance > 0) ?? null;

  return (
    <div>
      <h2 className="mb-1 text-xl font-extrabold tracking-tight text-(--ice)">فهرست بیمه‌نامه‌ها</h2>
      <div className="mb-4.5 text-[12.5px] text-(--ice-3)">
        جست‌وجو بر اساس شمارهٔ کامل، سریال، سال، کد رشته، نام، موبایل، کد ملی یا پلاک خودرو
      </div>

      <div className="mb-4.5 flex max-w-sm items-center gap-1.5">
        <input
          value={search}
          onChange={(e) => setFilters({ ...filters, search: e.target.value })}
          placeholder="شمارهٔ بیمه‌نامه، نام، موبایل، کد ملی، پلاک…"
          dir="ltr"
          className="w-full rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-right text-[13.5px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
        />
        {search && (
          <button
            type="button"
            onClick={() => setFilters({ ...filters, search: "" })}
            className="shrink-0 rounded-(--r) border border-(--edge-2) bg-(--btn-bg) px-2.5 py-2 text-[11.5px] text-(--ice-3) transition-colors hover:bg-(--btn-hov) hover:text-(--ice)"
          >
            پاک کردن
          </button>
        )}
      </div>

      <div className="mb-4.5 flex flex-wrap items-center gap-2">
        <select
          value={status}
          onChange={(e) => setFilters({ ...filters, status: e.target.value })}
          className={FILTER_SELECT}
        >
          {STATUS_OPTIONS.map((o) => (
            <option key={o.value} value={o.value}>
              {o.label}
            </option>
          ))}
        </select>
        <select
          value={installmentFilter}
          onChange={(e) => setFilters({ ...filters, installment: e.target.value })}
          className={FILTER_SELECT}
        >
          {INSTALLMENT_OPTIONS.map((o) => (
            <option key={o.value} value={o.value}>
              {o.label}
            </option>
          ))}
        </select>
        {(status || installmentFilter) && (
          <button
            type="button"
            onClick={() => setFilters({ ...filters, status: "", installment: "" })}
            className="text-[11.5px] text-(--ice-3) hover:text-(--ice)"
          >
            پاک کردن فیلترها
          </button>
        )}
      </div>

      <SavedViewsBar
        views={views}
        onApply={(v) => setFilters({ ...filters, status: v.status, installment: v.installment })}
        onSave={(name) => saveView(name, { status, installment: installmentFilter })}
        onRemove={removeView}
      />

      <ErrorBanner message={error} className="mb-4.5 text-[12.5px]" />

      {!error && items === null && <div className="text-[12.5px] text-(--ice-3)">در حال بارگذاری…</div>}

      {!error && items !== null && (
        <>
          <div className="mb-2 text-[11.5px] text-(--ice-3)">{fa(items.length)} بیمه‌نامه</div>
          {items.length === 0 ? (
            <EmptyState
              icon={FileTextIcon}
              title="بیمه‌نامه‌ای یافت نشد"
              description={
                search || status || installmentFilter
                  ? "هیچ بیمه‌نامه‌ای با این فیلترها مطابقت ندارد. فیلترها را پاک کنید یا عبارت جستجو را تغییر دهید."
                  : "هنوز بیمه‌نامه‌ای ثبت نشده است."
              }
              action={
                status || installmentFilter
                  ? { label: "پاک کردن فیلترها", onClick: () => setFilters({ ...filters, status: "", installment: "" }) }
                  : undefined
              }
            />
          ) : (
            <Table>
              <thead>
                <tr>
                  {["شمارهٔ بیمه‌نامه", "بیمه‌گذار", "رشته", "وضعیت", "مبلغ کل", "مانده", ""].map((h) => (
                    <Th key={h}>{h}</Th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {items.map((p) => (
                  <Tr key={p.id} onClick={() => openPolicy(p)}>
                    <Td className="py-2.75 font-semibold">{p.policyNumber}</Td>
                    <Td className="py-2.75 text-(--ice-3)">{p.customerFullName}</Td>
                    <Td className="py-2.75 text-(--ice-3)">{p.insuranceLineNameFa}</Td>
                    <Td className="py-2.75">
                      <StatusBadge tone={STATUS_TONE[p.status]}>{STATUS_LABEL[p.status]}</StatusBadge>
                    </Td>
                    <Td className="py-2.75">{money(p.totalReceivable)}</Td>
                    <Td className="py-2.75 font-bold">{money(p.balance)}</Td>
                    <Td className="py-2.75">
                      <div className="flex items-center justify-end gap-1.5">
                        {p.status === "PendingConfirmation" && (
                          <button
                            type="button"
                            onClick={(e) => {
                              e.stopPropagation();
                              confirm(p.id);
                            }}
                            className="rounded-(--r) border border-(--mint) bg-(--mint) px-2.5 py-1 text-[11.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105"
                          >
                            تأیید شد
                          </button>
                        )}
                        <button
                          type="button"
                          aria-label={`نمای سریع ${p.policyNumber}`}
                          title="نمای سریع"
                          onClick={(e) => {
                            e.stopPropagation();
                            setQuickView(p);
                          }}
                          className="rounded-(--r) border border-(--edge-2) bg-(--btn-bg) p-1.5 text-(--ice-3) transition-colors hover:bg-(--btn-hov) hover:text-(--ice)"
                        >
                          <EyeIcon size={14} />
                        </button>
                      </div>
                    </Td>
                  </Tr>
                ))}
              </tbody>
            </Table>
          )}
        </>
      )}

      <SlideOver
        open={quickView !== null}
        onOpenChange={(open) => !open && closeQuickView()}
        title={quickView?.policyNumber ?? ""}
        subtitle={
          quickView ? `${quickView.customerFullName} · ${quickView.insuranceLineNameFa}` : undefined
        }
        actions={
          quickView ? (
            <StatusBadge tone={STATUS_TONE[quickView.status]}>{STATUS_LABEL[quickView.status]}</StatusBadge>
          ) : undefined
        }
        footer={
          quickView ? (
            <div className="flex flex-wrap gap-2">
              <button
                type="button"
                onClick={() => {
                  const p = quickView;
                  closeQuickView();
                  openPolicy(p);
                }}
                className="inline-flex items-center gap-1.5 rounded-(--r) border border-(--mint) bg-(--mint) px-3 py-1.5 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105"
              >
                <ArrowSquareOutIcon size={14} />
                باز کردن پرونده
              </button>
              {quickView.status === "PendingConfirmation" && (
                <button
                  type="button"
                  onClick={() => confirm(quickView.id)}
                  className="rounded-(--r) border border-(--edge-2) bg-(--btn-bg) px-3 py-1.5 text-[12.5px] font-semibold text-(--ice-2) transition-colors hover:bg-(--btn-hov) hover:text-(--ice)"
                >
                  تأیید بیمه‌نامه
                </button>
              )}
            </div>
          ) : undefined
        }
      >
        <ErrorBanner message={quickError} className="text-[12.5px]" />
        {!quickError && !quickFile && (
          <div className="text-[12.5px] text-(--ice-3)">در حال بارگذاری جزئیات…</div>
        )}
        {quickFile && (
          <div className="space-y-4">
            <section>
              <h3 className="mb-1.5 text-[11.5px] font-semibold text-(--ice-3)">
                شکست مبالغ <span className="font-normal">(تومان)</span>
              </h3>
              <div className="rounded-(--r) border border-(--edge) bg-(--slate) px-3 py-1.5">
                <AmountRow label="حق بیمه خالص" value={quickFile.netPremium} />
                <AmountRow label="عوارض قانونی" value={quickFile.levies} />
                <AmountRow label="مالیات بر ارزش افزوده" value={quickFile.vatAmount} />
                <AmountRow label="کارمزد خدمات" value={quickFile.serviceFee} />
                <AmountRow
                  label={
                    quickFile.downPaymentReceived ? "پیش‌پرداخت (دریافت‌شده)" : "پیش‌پرداخت (دریافت‌نشده)"
                  }
                  value={quickFile.downPayment}
                />
                <AmountRow label="مبلغ کل قابل دریافت" value={quickFile.totalReceivable} strong />
                <AmountRow label="مانده" value={quickView?.balance ?? 0} strong />
              </div>
              {quickFile.marketerFullName && (
                <div className="mt-1.5 text-[11.5px] text-(--ice-3)">
                  بازاریاب: <span className="text-(--ice-2)">{quickFile.marketerFullName}</span>
                </div>
              )}
            </section>

            <section>
              <h3 className="mb-1.5 text-[11.5px] font-semibold text-(--ice-3)">اقساط</h3>
              <div className="flex items-center justify-between rounded-(--r) border border-(--edge) bg-(--slate) px-3 py-2 text-[12.5px] text-(--ice-2)">
                <span>تسویه‌شده</span>
                <span className="tabular-nums font-semibold text-(--ice)">
                  {fa(settledInstallments)} از {fa(quickFile.installments.length)}
                </span>
              </div>
              {nextInstallment ? (
                <div className="mt-1.5 rounded-(--r) border border-(--amber)/40 bg-(--amber)/10 px-3 py-2 text-[12px] text-(--amber)">
                  قسط بعدی: {fa(nextInstallment.seqNo)} — {toJalaliDisplay(nextInstallment.dueDate)} —{" "}
                  <span className="tabular-nums font-semibold">{money(nextInstallment.balance)} تومان</span>
                </div>
              ) : (
                <div className="mt-1.5 rounded-(--r) border border-(--mint)/35 bg-(--mint)/10 px-3 py-2 text-[12px] text-(--mint)">
                  همهٔ اقساط تسویه شده‌اند.
                </div>
              )}
            </section>

            <section>
              <h3 className="mb-1.5 text-[11.5px] font-semibold text-(--ice-3)">تاریخچه</h3>
              {quickFile.timeline.length === 0 ? (
                <div className="text-[12px] text-(--ice-3)">رویدادی ثبت نشده است.</div>
              ) : (
                <div className="overflow-hidden rounded-(--r) border border-(--edge)">
                  {quickFile.timeline.slice(0, 5).map((t, idx) => (
                    <div key={idx} className="border-t border-(--edge) px-3 py-2 text-[12px] first:border-t-0">
                      <div className="text-(--ice-2)">{t.description}</div>
                      <div className="mt-0.5 text-[11px] text-(--ice-3)">
                        {t.actorDisplayName} · {toJalaliDateTimeDisplay(t.occurredAt)}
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

/** One labelled amount in the drawer's breakdown: label on the right (RTL), figure on the left,
 * always tabular so amounts line up with the list columns behind the panel. */
function AmountRow({ label, value, strong = false }: { label: string; value: number; strong?: boolean }) {
  return (
    <div className="flex items-center justify-between gap-3 border-b border-(--edge) py-1.5 last:border-b-0">
      <span className="text-[12px] text-(--ice-3)">{label}</span>
      <span
        className={`tabular-nums text-[13px] ${strong ? "font-bold text-(--ice)" : "text-(--ice-2)"}`}
      >
        {money(value)}
      </span>
    </div>
  );
}
