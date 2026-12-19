import { useCallback, useEffect, useState } from "react";
import * as Dialog from "@radix-ui/react-dialog";
import { useTabsStore } from "../../app/store/tabsStore";
import { useDraftState } from "../shell/useDraftState";
import { useLiveReload } from "../shell/useLiveReload";
import { api, ApiError } from "../../lib/api";
import { fa, money } from "../../lib/persian";
import { toJalaliDateTimeDisplay, toJalaliDisplay } from "../../lib/jalali";
import { EmptyState } from "../../components/EmptyState";
import { Table, Td, Th, Tr } from "../../components/Table";
import { SlideOver } from "../../components/SlideOver";
import { StatusBadge } from "../../components/StatusBadge";
import { CustomerNameDialog, type CustomerNameDto } from "./CustomerNameDialog";
import { ArrowSquareOutIcon, PencilSimpleIcon, TrashSimpleIcon, UsersIcon } from "@phosphor-icons/react";
import { ErrorBanner } from "../../components/ErrorState";

interface CustomerListItemDto {
  id: string;
  fullName: string;
  mobile: string | null;
  policyCount: number;
  canDelete: boolean;
  firstName: string | null;
  lastName: string | null;
}

interface CustomerFileDto {
  customerId: string;
  fullName: string;
  mobile: string | null;
  nationalIdMasked: string | null;
  aggregateBalance: number;
  policies: {
    policyId: string;
    policyNumber: string;
    insuranceLineNameFa: string;
    status: string;
    totalReceivable: number;
    balance: number;
  }[];
  payments: { id: string; amount: number; paidOn: string; method: string; referenceNo: string | null; allocatedTo: string[] }[];
  collateral: { id: string; policyNumber: string; type: string; amount: number; dueDate: string | null; status: string }[];
  timeline: { actorDisplayName: string; occurredAt: string; description: string }[];
}

export function CustomersListPage() {
  const openTab = useTabsStore((s) => s.openTab);
  const [search, setSearch] = useDraftState<string>("search", "");
  const [customers, setCustomers] = useState<CustomerListItemDto[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [quickView, setQuickView] = useState<CustomerListItemDto | null>(null);
  const [quickFile, setQuickFile] = useState<CustomerFileDto | null>(null);
  const [quickError, setQuickError] = useState<string | null>(null);
  const [pendingDelete, setPendingDelete] = useState<CustomerListItemDto | null>(null);
  const [deleting, setDeleting] = useState(false);
  const [nameTarget, setNameTarget] = useState<{
    id: string;
    fullName: string;
    firstName: string | null;
    lastName: string | null;
  } | null>(null);

  /** The list already carries the editable halves, so the dialog opens without another request. */
  function openNameDialog(customer: CustomerListItemDto) {
    setNameTarget({
      id: customer.id,
      fullName: customer.fullName,
      firstName: customer.firstName,
      lastName: customer.lastName,
    });
  }

  function applyName(dto: CustomerNameDto) {
    setCustomers((prev) =>
      prev ? prev.map((c) => (c.id === dto.customerId ? { ...c, fullName: dto.fullName } : c)) : prev,
    );
    setNameTarget((prev) =>
      prev && prev.id === dto.customerId
        ? { ...prev, fullName: dto.fullName, firstName: dto.firstName, lastName: dto.lastName }
        : prev,
    );
  }

  const reload = () => {
    const query = search.trim() ? `?search=${encodeURIComponent(search.trim())}` : "";
    api
      .get<CustomerListItemDto[]>(`/customers${query}`)
      .then((data) => {
        setCustomers(data);
        setError(null);
      })
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در بارگذاری فهرست مشتریان"));
  };

  useEffect(() => {
    const handle = setTimeout(reload, 250);
    return () => clearTimeout(handle);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [search]);

  useLiveReload(reload);

  function openCustomer(customer: CustomerListItemDto) {
    openTab({
      navType: "customer-file",
      page: "customer-file",
      kind: "multi-record",
      recordId: customer.id,
      title: customer.fullName,
      payload: { customerId: customer.id },
    });
  }

  // AGENTS.md §1.4 — a row opens the slide-over with the customer's money breakdown, their
  // policies/cheques and the audit timeline, instead of rewriting the tab the agent is reading.
  const quickId = quickView?.id ?? null;
  const loadQuickFile = useCallback(() => {
    if (!quickId) return;
    api
      .get<CustomerFileDto>(`/customers/${quickId}/file`)
      .then((data) => {
        setQuickFile(data);
        setQuickError(null);
      })
      .catch((err) => setQuickError(err instanceof ApiError ? err.message : "خطا در بارگذاری پروندهٔ مشتری"));
  }, [quickId]);

  useEffect(() => {
    setQuickFile(null);
    setQuickError(null);
    loadQuickFile();
  }, [loadQuickFile]);

  function closeQuickView() {
    setQuickView(null);
    setQuickFile(null);
    setQuickError(null);
  }

  async function confirmDelete() {
    if (!pendingDelete || deleting) return;
    setDeleting(true);
    setError(null);
    try {
      await api.delete(`/customers/${pendingDelete.id}`);
      const deletedId = pendingDelete.id;
      setCustomers((prev) => prev?.filter((c) => c.id !== deletedId) ?? prev);
      setPendingDelete(null);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "حذف مشتری ناموفق بود.");
    } finally {
      setDeleting(false);
    }
  }

  return (
    <div>
      <h2 className="mb-1 text-xl font-extrabold tracking-tight text-(--ice)">
        فهرست <em className="font-extralight not-italic text-(--ice-2)">مشتریان</em>
      </h2>
      <div className="mb-4.5 text-[12.5px] text-(--ice-3)">جست‌وجو بر اساس نام، کد ملی، شمارهٔ همراه یا پلاک خودرو</div>

      <input
        value={search}
        onChange={(e) => setSearch(e.target.value)}
        placeholder="نام، کد ملی، موبایل، پلاک…"
        className="mb-4.5 w-full max-w-sm rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[13.5px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
      />

      <ErrorBanner message={error} className="mb-4.5 text-[12.5px]" />

      {!error && customers === null && <div className="text-[12.5px] text-(--ice-3)">در حال بارگذاری…</div>}

      {!error && customers !== null && (
        <>
          <div className="mb-2 text-[11.5px] text-(--ice-3)">{fa(customers.length)} مشتری</div>
          {customers.length === 0 ? (
            <EmptyState
              icon={UsersIcon}
              title="مشتری‌ای یافت نشد."
              description={
                search.trim()
                  ? "هیچ مشتری‌ای با این عبارت مطابقت ندارد؛ جستجو را تغییر دهید یا پاک کنید."
                  : "هنوز مشتری‌ای در دفتر شما ثبت نشده است."
              }
              action={search.trim() ? { label: "پاک کردن جستجو", onClick: () => setSearch("") } : undefined}
            />
          ) : (
            <Table>
              <thead>
                <tr>
                  {["نام", "شمارهٔ همراه", "تعداد بیمه‌نامه", ""].map((h) => (
                    <Th key={h}>{h}</Th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {customers.map((c) => (
                  <Tr key={c.id} onClick={() => setQuickView(c)}>
                    <Td className="py-2.75 font-semibold">{c.fullName}</Td>
                    <Td className="py-2.75 text-(--ice-3)">{c.mobile ? fa(c.mobile) : "—"}</Td>
                    <Td className="py-2.75">{fa(c.policyCount)}</Td>
                    <Td className="py-2.75">
                      <div className="flex items-center gap-1">
                        <button
                          type="button"
                          title="ویرایش نام مشتری"
                          onClick={(e) => {
                            e.stopPropagation();
                            void openNameDialog(c);
                          }}
                          className="inline-flex items-center gap-1 rounded-(--r) px-2 py-1 text-[11.5px] font-semibold text-(--ice-2) hover:bg-(--hov)"
                        >
                          <PencilSimpleIcon size={14} /> نام
                        </button>
                        {c.canDelete ? (
                          <button
                            type="button"
                            title="حذف فیزیکی؛ فقط برای مشتری کاملاً بدون سابقه"
                            onClick={(e) => {
                              e.stopPropagation();
                              setPendingDelete(c);
                            }}
                            className="inline-flex items-center gap-1 rounded-(--r) px-2 py-1 text-[11.5px] font-semibold text-(--ember) hover:bg-(--ember)/10"
                          >
                            <TrashSimpleIcon size={14} /> حذف
                          </button>
                        ) : (
                          <span className="text-[11px] text-(--ice-3)">—</span>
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

      <SlideOver
        open={quickView !== null}
        onOpenChange={(open) => !open && closeQuickView()}
        title={quickView?.fullName ?? ""}
        subtitle={
          quickView
            ? [quickView.mobile ? fa(quickView.mobile) : null, `${fa(quickView.policyCount)} بیمه‌نامه`]
                .filter(Boolean)
                .join(" · ")
            : undefined
        }
        footer={
          quickView ? (
            <button
              type="button"
              onClick={() => {
                const customer = quickView;
                closeQuickView();
                openCustomer(customer);
              }}
              className="inline-flex items-center gap-1.5 rounded-(--r) border border-(--mint) bg-(--mint) px-3 py-1.5 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105"
            >
              <ArrowSquareOutIcon size={14} />
              باز کردن پروندهٔ کامل
            </button>
          ) : undefined
        }
      >
        <ErrorBanner message={quickError} className="text-[12.5px]" />
        {!quickError && !quickFile && <div className="text-[12.5px] text-(--ice-3)">در حال بارگذاری…</div>}
        {quickFile && (
          <div className="space-y-4">
            <section>
              <h3 className="mb-1.5 text-[11.5px] font-semibold text-(--ice-3)">شکست مبالغ</h3>
              <div className="rounded-(--r) border border-(--edge) bg-(--slate) px-3">
                <MoneyRow label="ماندهٔ کل" value={quickFile.aggregateBalance} strong />
                <MoneyRow
                  label="جمع قابل دریافت بیمه‌نامه‌ها"
                  value={quickFile.policies.reduce((sum, policy) => sum + policy.totalReceivable, 0)}
                />
              </div>
              {quickFile.nationalIdMasked && (
                <div className="mt-1.5 text-[11.5px] text-(--ice-3)">
                  کد ملی: <span className="tabular-nums text-(--ice-2)">{fa(quickFile.nationalIdMasked)}</span>
                </div>
              )}
            </section>

            <section>
              <h3 className="mb-1.5 text-[11.5px] font-semibold text-(--ice-3)">بیمه‌نامه‌ها</h3>
              {quickFile.policies.length === 0 ? (
                <div className="text-[12px] text-(--ice-3)">این مشتری هیچ بیمه‌نامه‌ای ندارد.</div>
              ) : (
                <div className="overflow-hidden rounded-(--r) border border-(--edge)">
                  {quickFile.policies.map((policy) => (
                    <div
                      key={policy.policyId}
                      className="flex items-center justify-between gap-2 border-t border-(--edge) px-3 py-2 text-[12px] first:border-t-0"
                    >
                      <div className="min-w-0">
                        <div className="truncate font-semibold text-(--ice)">{fa(policy.policyNumber)}</div>
                        <div className="mt-0.5 text-[11px] text-(--ice-3)">{policy.insuranceLineNameFa}</div>
                      </div>
                      <div className="flex shrink-0 items-center gap-2">
                        <span className="tabular-nums text-(--ice-2)">{money(policy.balance)}</span>
                        <StatusBadge tone={policy.status === "Cancelled" ? "ember" : policy.status === "Settled" ? "moss" : "mint"}>
                          {policy.status === "Cancelled"
                            ? "باطل‌شده"
                            : policy.status === "Settled"
                              ? "تسویه‌شده"
                              : policy.status === "PendingConfirmation"
                                ? "در انتظار تأیید"
                                : "فعال"}
                        </StatusBadge>
                      </div>
                    </div>
                  ))}
                </div>
              )}
            </section>

            {quickFile.collateral.length > 0 && (
              <section>
                <h3 className="mb-1.5 text-[11.5px] font-semibold text-(--ice-3)">چک‌ها و وثیقه‌ها</h3>
                <div className="overflow-hidden rounded-(--r) border border-(--edge)">
                  {quickFile.collateral.map((item) => (
                    <div
                      key={item.id}
                      className="flex items-center justify-between gap-2 border-t border-(--edge) px-3 py-2 text-[12px] first:border-t-0"
                    >
                      <div className="min-w-0">
                        <div className="truncate text-(--ice-2)">{item.type}</div>
                        <div className="mt-0.5 text-[11px] text-(--ice-3)">
                          {fa(item.policyNumber)}
                          {item.dueDate ? ` · ${toJalaliDisplay(item.dueDate)}` : ""}
                        </div>
                      </div>
                      <span className="shrink-0 tabular-nums text-(--ice-2)">{money(item.amount)}</span>
                    </div>
                  ))}
                </div>
              </section>
            )}

            <section>
              <h3 className="mb-1.5 text-[11.5px] font-semibold text-(--ice-3)">آخرین پرداخت‌ها</h3>
              {quickFile.payments.length === 0 ? (
                <div className="text-[12px] text-(--ice-3)">پرداختی برای این مشتری ثبت نشده است.</div>
              ) : (
                <div className="overflow-hidden rounded-(--r) border border-(--edge)">
                  {quickFile.payments.slice(0, 5).map((payment) => (
                    <div
                      key={payment.id}
                      className="flex items-center justify-between gap-2 border-t border-(--edge) px-3 py-2 text-[12px] first:border-t-0"
                    >
                      <div className="min-w-0">
                        <div className="text-(--ice-2)">{toJalaliDisplay(payment.paidOn)}</div>
                        <div className="mt-0.5 truncate text-[11px] text-(--ice-3)">
                          {payment.method}
                          {payment.referenceNo ? ` · ${fa(payment.referenceNo)}` : ""}
                        </div>
                      </div>
                      <span className="shrink-0 tabular-nums font-semibold text-(--ice)">{money(payment.amount)}</span>
                    </div>
                  ))}
                </div>
              )}
            </section>

            <section>
              <h3 className="mb-1.5 text-[11.5px] font-semibold text-(--ice-3)">تاریخچه</h3>
              {quickFile.timeline.length === 0 ? (
                <div className="text-[12px] text-(--ice-3)">رویدادی ثبت نشده است.</div>
              ) : (
                <div className="overflow-hidden rounded-(--r) border border-(--edge)">
                  {quickFile.timeline.slice(0, 5).map((entry, idx) => (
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

      {nameTarget && (
        <CustomerNameDialog
          open
          customerId={nameTarget.id}
          fullName={nameTarget.fullName}
          firstName={nameTarget.firstName}
          lastName={nameTarget.lastName}
          onOpenChange={(open) => !open && setNameTarget(null)}
          onSaved={applyName}
        />
      )}

      <Dialog.Root open={pendingDelete !== null} onOpenChange={(open) => !open && !deleting && setPendingDelete(null)}>
        <Dialog.Portal>
          <Dialog.Overlay className="fixed inset-0 z-[60] bg-black/55" />
          <Dialog.Content className="fixed inset-0 z-[60] overflow-y-auto">
            <div className="grid min-h-full place-items-center p-5">
              <div className="w-full max-w-[410px] rounded-(--r-lg) border border-(--edge-2) bg-(--slate) p-5.5 shadow-[var(--sh)]">
              <Dialog.Title className="mb-1.5 text-[15px] font-bold text-(--ice)">حذف فیزیکی مشتری</Dialog.Title>
              <Dialog.Description className="text-[13px] leading-relaxed text-(--ice-2)">
                آیا از حذف دائمی «{pendingDelete?.fullName}» مطمئن هستید؟ این عملیات برگشت‌پذیر نیست و فقط چون مشتری هنوز هیچ سابقه‌ای ندارد مجاز است.
              </Dialog.Description>
              <ErrorBanner message={error} className="mt-3 text-[12px]" />
              <div className="mt-5 flex justify-end gap-2">
                <button type="button" onClick={() => setPendingDelete(null)} disabled={deleting} className="rounded-(--r) border border-(--edge-2) px-4 py-2 text-[12.5px] font-semibold text-(--ice-2) disabled:opacity-50">انصراف</button>
                <button type="button" onClick={() => void confirmDelete()} disabled={deleting} className="rounded-(--r) border border-(--ember) bg-(--ember) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) disabled:opacity-50">
                  {deleting ? "در حال حذف…" : "حذف دائمی"}
                </button>
              </div>
            </div>
            </div>
          </Dialog.Content>
        </Dialog.Portal>
      </Dialog.Root>
    </div>
  );
}

/** One labelled amount in the drawer's breakdown: label on the right (RTL), figure on the left,
 * always tabular so the figures line up with the list columns behind the panel. */
function MoneyRow({ label, value, strong = false }: { label: string; value: number; strong?: boolean }) {
  return (
    <div className="flex items-center justify-between gap-3 border-b border-(--edge) py-1.5 last:border-b-0">
      <span className="text-[12px] text-(--ice-3)">{label}</span>
      <span className={`tabular-nums text-[13px] ${strong ? "font-bold text-(--ice)" : "text-(--ice-2)"}`}>
        {money(value)}
      </span>
    </div>
  );
}
