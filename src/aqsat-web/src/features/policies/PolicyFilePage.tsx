import { useCallback, useEffect, useState, type ReactNode } from "react";
import * as Dialog from "@radix-ui/react-dialog";
import { useTabsStore } from "../../app/store/tabsStore";
import { useAuthStore } from "../../app/store/authStore";
import { useTabKey } from "../shell/TabContext";
import { PresenceLockBar } from "../concurrency/PresenceLockBar";
import { useLiveReload } from "../shell/useLiveReload";
import { api, ApiError } from "../../lib/api";
import { fa, money } from "../../lib/persian";
import { toJalaliDateTimeDisplay, toJalaliDisplay, todayIsoLocal } from "../../lib/jalali";
import { StatusBadge } from "../../components/StatusBadge";
import { EmptyState } from "../../components/EmptyState";
import { Table, Td, Th, Tr } from "../../components/Table";
import { MoneyInput } from "../../components/MoneyInput";
import { JalaliDateField } from "../../components/JalaliDateField";
import { EditInstallmentDialog, type EditInstallmentTarget } from "../installments/EditInstallmentDialog";
import { RecordPaymentDialog } from "../today/RecordPaymentDialog";
import { ENDORSEMENT_TYPE_LABELS, EndorsementDialog } from "./EndorsementDialog";
import { PolicyCustomerEditDialog, type PolicyCustomerContact } from "./PolicyCustomerEditDialog";
import {
  PolicyInfoCorrectionDialog,
  type PolicyPropertyDetails,
  type PolicyVehicleDetails,
} from "./PolicyInfoCorrectionDialog";
import { SlideOver } from "../../components/SlideOver";
import { ArrowCounterClockwiseIcon, CalendarBlankIcon, ClockIcon, CoinsIcon, PaperclipIcon, PencilSimpleIcon, ProhibitIcon } from "@phosphor-icons/react";
import { ErrorBanner } from "../../components/ErrorState";

interface PolicyFilePayload {
  policyId: string;
}

interface PolicyInstallmentDto {
  id: string;
  seqNo: number;
  dueDate: string;
  settlementDeadline: string;
  amount: number;
  paidAmount: number;
  balance: number;
  status: string;
  isManuallyEdited: boolean;
  paidOn: string | null;
}

interface PolicyEndorsementDto {
  id: string;
  endorsementNo: string;
  type: string;
  issueDate: string;
  premiumDelta: number;
  serviceFeeDelta: number;
  leviesDelta: number;
  description: string | null;
}

interface PolicyCommissionRowDto {
  id: string;
  installmentSeqNo: number | null;
  amount: number;
  status: string;
  eligibleAt: string | null;
  paidAt: string | null;
}

interface CancelPreviewDto {
  canCancelDirectly: boolean;
  blocker: string | null;
  collected: number;
  elapsedMonths: number;
  totalMonths: number;
  elapsedPremium: number;
  receivableDebt: number;
}

interface TimelineEntryDto {
  actorDisplayName: string;
  occurredAt: string;
  description: string;
}

interface PolicyCancellationRefundDto {
  amount: number;
  paidOn: string;
  fundName: string | null;
  referenceNo: string | null;
}

interface PolicyFileDto {
  policyId: string;
  policyNumber: string;
  customerId: string;
  customerFullName: string;
  insuranceLineNameFa: string;
  status: string;
  netPremium: number;
  levies: number;
  vatAmount: number;
  serviceFee: number;
  totalReceivable: number;
  downPayment: number;
  downPaymentDueDate: string | null;
  downPaymentReceived: boolean;
  marketerFullName: string | null;
  marketerId: string | null;
  installments: PolicyInstallmentDto[];
  endorsements: PolicyEndorsementDto[];
  commissions: PolicyCommissionRowDto[];
  timeline: TimelineEntryDto[];
  issueDate: string;
  startDate: string;
  endDate: string;
  installmentCount: number;
  insurerName: string | null;
  vehiclePlate: string | null;
  vehicleType: string | null;
  vehicleManufactureYear: number | null;
  vehicleChassis: string | null;
  vehicleEngineNumber: string | null;
  vehicleVin: string | null;
  propertyAddress: string | null;
  propertyPostalCode: string | null;
  occupationTitle: string | null;
  cancellationReason: string | null;
  cancelledAt: string | null;
  rowVersion: string | null;
  cancellationRefund?: PolicyCancellationRefundDto | null;
  customerContact?: PolicyCustomerContact | null;
  insuranceLineId?: string | null;
  requiresVehicle?: boolean;
  requiresProperty?: boolean;
  requiresOccupation?: boolean;
  vehicleDetails?: PolicyVehicleDetails | null;
  propertyDetails?: PolicyPropertyDetails | null;
}

const INSTALLMENT_STATUS_LABEL: Record<string, string> = {
  Unpaid: "پرداخت‌نشده",
  Partial: "پرداخت جزئی",
  Settled: "تسویه‌شده",
};

const STATUS_LABEL: Record<string, string> = {
  Active: "فعال",
  Settled: "تسویه‌شده",
  Cancelled: "باطل‌شده",
  PendingConfirmation: "در انتظار تأیید مشتری",
};

const STATUS_TONE: Record<string, "mint" | "moss" | "amber" | "ember"> = {
  Active: "mint",
  Settled: "moss",
  Cancelled: "ember",
  PendingConfirmation: "amber",
};

interface MarketerOptionDto {
  id: string;
  fullName: string;
  ratePercent: number | null;
}

const timeLabel = toJalaliDateTimeDisplay;

export function PolicyFilePage() {
  const tabKey = useTabKey();
  const tab = useTabsStore((s) => s.tabs.find((t) => t.key === tabKey));
  const openTab = useTabsStore((s) => s.openTab);
  const permissions = useAuthStore((s) => s.user?.permissions) ?? [];
  const canWrite = permissions.includes("Policy.Write");
  const payload = tab?.payload as PolicyFilePayload | undefined;

  const [file, setFile] = useState<PolicyFileDto | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [editingInstallment, setEditingInstallment] = useState<EditInstallmentTarget | null>(null);
  const [tabSection, setTabSection] = useState<"installments" | "endorsements" | "commissions" | "timeline" | "preview">("installments");
  const [endorsementOpen, setEndorsementOpen] = useState(false);
  const [editNumberOpen, setEditNumberOpen] = useState(false);
  const [numberInput, setNumberInput] = useState("");
  const [numberReason, setNumberReason] = useState("");
  const [savingNumber, setSavingNumber] = useState(false);
  const [numberError, setNumberError] = useState<string | null>(null);
  const [moneyOpen, setMoneyOpen] = useState(false);
  const [moneyNet, setMoneyNet] = useState("");
  const [moneyFee, setMoneyFee] = useState("");
  const [moneyLevies, setMoneyLevies] = useState("");
  const [moneyReason, setMoneyReason] = useState("");
  const [savingMoney, setSavingMoney] = useState(false);
  const [moneyError, setMoneyError] = useState<string | null>(null);
  const [cancelOpen, setCancelOpen] = useState(false);
  const [cancelling, setCancelling] = useState(false);
  const [cancelReason, setCancelReason] = useState("");
  const [cancelError, setCancelError] = useState<string | null>(null);
  const [cancelPreview, setCancelPreview] = useState<CancelPreviewDto | null>(null);
  const [cancelPreviewLoading, setCancelPreviewLoading] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const [endorsementInitialType, setEndorsementInitialType] = useState<string | undefined>(undefined);
  const [reopenOpen, setReopenOpen] = useState(false);
  const [reopening, setReopening] = useState(false);
  const [reopenReason, setReopenReason] = useState("");
  const [refundReturnedOn, setRefundReturnedOn] = useState(todayIsoLocal());
  const [refundReturnReferenceNo, setRefundReturnReferenceNo] = useState("");
  const [reopenError, setReopenError] = useState<string | null>(null);
  const [settleOpen, setSettleOpen] = useState(false);
  const [settlePaying, setSettlePaying] = useState(false);
  const [marketerOpen, setMarketerOpen] = useState(false);
  const [marketerOptions, setMarketerOptions] = useState<MarketerOptionDto[] | null>(null);
  const [marketerSelection, setMarketerSelection] = useState("");
  const [marketerError, setMarketerError] = useState<string | null>(null);
  const [savingMarketer, setSavingMarketer] = useState(false);
  const [customerEditOpen, setCustomerEditOpen] = useState(false);
  const [infoCorrectionOpen, setInfoCorrectionOpen] = useState(false);

  const load = useCallback(() => {
    if (!payload?.policyId) return;
    api
      .get<PolicyFileDto>(`/policies/${payload.policyId}/file`)
      .then((data) => {
        setFile(data);
        setError(null);
      })
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در بارگذاری پروندهٔ بیمه‌نامه"));
  }, [payload?.policyId]);

  useEffect(() => {
    load();
  }, [load]);

  useLiveReload(load);

  if (!payload) return null;

  // Early settlement (owner decision: no discount) — pay every remaining installment at once. The
  // down payment is a separate receipt in this system, so it must already be received; otherwise
  // the policy would be called settled while a receipt is still missing.
  const unsettledInstallments = (file?.installments ?? []).filter((i) => i.balance > 0);
  const settlementTotal = unsettledInstallments.reduce((sum, i) => sum + i.balance, 0);
  const downPaymentBlocksSettlement = !!file && file.downPayment > 0 && !file.downPaymentReceived;

  async function transitionStatus(action: "mark-pending-confirmation" | "confirm") {
    if (!payload?.policyId) return;
    setBusy(true);
    setError(null);
    try {
      await api.put(`/policies/${payload.policyId}/${action}`, {});
      load();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "تغییر وضعیت ناموفق بود.");
    } finally {
      setBusy(false);
    }
  }

  function openCustomer() {
    if (!file) return;
    openTab({
      navType: "customer-file",
      page: "customer-file",
      kind: "multi-record",
      recordId: file.customerId,
      title: file.customerFullName,
      payload: { customerId: file.customerId },
    });
  }

  function openEditNumber() {
    if (!file) return;
    setNumberInput(file.policyNumber);
    setNumberReason("");
    setNumberError(null);
    setEditNumberOpen(true);
  }

  async function saveNumber() {
    if (!payload?.policyId) return;
    const reason = numberReason.trim();
    if (!reason) {
      setNumberError("دلیل اصلاح شماره را وارد کنید.");
      return;
    }
    setSavingNumber(true);
    setNumberError(null);
    try {
      await api.put(`/policies/${payload.policyId}/number`, { policyNumber: numberInput.trim(), reason });
      setEditNumberOpen(false);
      load();
    } catch (err) {
      setNumberError(err instanceof ApiError ? err.message : "ویرایش شمارهٔ بیمه‌نامه ناموفق بود.");
    } finally {
      setSavingNumber(false);
    }
  }

  function openMoneyDialog() {
    if (!file) return;
    setMoneyNet(String(Math.round(file.netPremium)));
    setMoneyFee(String(Math.round(file.serviceFee)));
    setMoneyLevies(String(Math.round(file.levies)));
    setMoneyReason("");
    setMoneyError(null);
    setMoneyOpen(true);
  }

  async function saveMoney() {
    if (!payload?.policyId) return;
    const reason = moneyReason.trim();
    if (!reason) {
      setMoneyError("دلیل اصلاح مبلغ را وارد کنید.");
      return;
    }
    const netPremium = Number(moneyNet || 0);
    if (!(netPremium > 0)) {
      setMoneyError("حق بیمه باید عددی بزرگ‌تر از صفر باشد.");
      return;
    }
    setSavingMoney(true);
    setMoneyError(null);
    try {
      await api.put(`/policies/${payload.policyId}/premium`, {
        netPremium,
        serviceFee: Number(moneyFee || 0),
        levies: Number(moneyLevies || 0),
        reason,
      });
      setMoneyOpen(false);
      load();
    } catch (err) {
      setMoneyError(err instanceof ApiError ? err.message : "اصلاح مبلغ بیمه‌نامه ناموفق بود.");
    } finally {
      setSavingMoney(false);
    }
  }

  function openMarketerDialog() {
    if (!payload?.policyId || !file) return;
    setMarketerSelection(file.marketerId ?? "");
    setMarketerError(null);
    setMarketerOptions(null);
    setMarketerOpen(true);
    api
      .get<MarketerOptionDto[]>(`/policies/marketer-options?policyId=${payload.policyId}`)
      .then(setMarketerOptions)
      .catch((err) => {
        setMarketerOptions([]);
        setMarketerError(err instanceof ApiError ? err.message : "خطا در بارگذاری بازاریاب‌ها");
      });
  }

  async function saveMarketer() {
    if (!payload?.policyId) return;
    setSavingMarketer(true);
    setMarketerError(null);
    try {
      await api.put(`/policies/${payload.policyId}/marketer`, {
        marketerId: marketerSelection || null,
      });
      setMarketerOpen(false);
      load();
    } catch (err) {
      setMarketerError(err instanceof ApiError ? err.message : "تخصیص بازاریاب ناموفق بود.");
    } finally {
      setSavingMarketer(false);
    }
  }

  async function cancelPolicy() {
    if (!payload?.policyId || !cancelReason.trim()) return;
    setCancelling(true);
    setCancelError(null);
    try {
      await api.put(`/policies/${payload.policyId}/cancel`, { reason: cancelReason.trim() });
      setCancelOpen(false);
      setCancelReason("");
      setCancelPreview(null);
      setNotice("بیمه‌نامه ابطال شد.");
      load();
    } catch (err) {
      setCancelError(err instanceof ApiError ? err.message : "ابطال بیمه‌نامه ناموفق بود.");
    } finally {
      setCancelling(false);
    }
  }

  async function reopenPolicy() {
    if (!payload?.policyId || !reopenReason.trim()) return;
    const refund = file?.cancellationRefund;
    if (refund && !refundReturnedOn) return;
    setReopening(true);
    setReopenError(null);
    try {
      await api.put(`/policies/${payload.policyId}/reopen`, {
        reason: reopenReason.trim(),
        ...(refund
          ? {
              refundReturnedOn,
              refundReturnReferenceNo: refundReturnReferenceNo.trim() || null,
            }
          : {}),
      });
      setReopenOpen(false);
      setReopenReason("");
      setRefundReturnedOn(todayIsoLocal());
      setRefundReturnReferenceNo("");
      setNotice("بیمه‌نامه از ابطال برگشت.");
      load();
    } catch (err) {
      setReopenError(err instanceof ApiError ? err.message : "برگشت از ابطال ناموفق بود.");
    } finally {
      setReopening(false);
    }
  }

  return (
    <div>
      <ErrorBanner message={error} className="mb-4.5 text-[12.5px]" />
      {notice && (
        <div className="mb-4.5 rounded-(--r-lg) border border-(--mint)/40 bg-(--mint)/10 px-3.5 py-2.5 text-[13px] text-(--mint)">
          {notice}
          <button type="button" onClick={() => setNotice(null)} className="ms-3 text-[11.5px] underline">بستن</button>
        </div>
      )}

      {!error && file === null && <div className="text-[12.5px] text-(--ice-3)">در حال بارگذاری…</div>}

      {file && (
        <>
          <PresenceLockBar entityType="Policy" entityId={payload.policyId} />
          <div className="mb-4.5 flex flex-wrap items-center justify-between gap-2">
            <h2 className="flex items-center gap-1.5 text-xl font-extrabold tracking-tight text-(--ice)">
              پروندهٔ <em className="font-extralight not-italic text-(--ice-2)">{fa(file.policyNumber)}</em>
              <button
                type="button"
                onClick={openEditNumber}
                title="ویرایش شمارهٔ بیمه‌نامه"
                className="grid h-6 w-6 place-items-center rounded-(--r) text-(--ice-3) transition-colors hover:bg-(--hov) hover:text-(--ice)"
              >
                <PencilSimpleIcon size={13} weight="bold" />
              </button>
            </h2>
            <div className="flex items-center gap-2">
              <StatusBadge tone={STATUS_TONE[file.status] ?? "neutral"}>
                {STATUS_LABEL[file.status] ?? file.status}
              </StatusBadge>
              {file.status === "Active" && (
                <button
                  type="button"
                  onClick={() => void transitionStatus("mark-pending-confirmation")}
                  disabled={busy}
                  className="rounded-(--r) border border-(--amber)/60 bg-transparent px-2.5 py-1 text-[11.5px] font-semibold text-(--amber) transition-colors hover:bg-(--amber)/10 disabled:cursor-not-allowed disabled:opacity-50"
                >
                  انتقال به «در انتظار تأیید مشتری»
                </button>
              )}
              {file.status === "PendingConfirmation" && (
                <button
                  type="button"
                  onClick={() => void transitionStatus("confirm")}
                  disabled={busy}
                  className="rounded-(--r) border border-(--mint) bg-(--mint) px-2.5 py-1 text-[11.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105 disabled:cursor-not-allowed disabled:opacity-50"
                >
                  تأیید مشتری
                </button>
              )}
              {file.status === "Active" && unsettledInstallments.length > 0 && (
                <button
                  type="button"
                  onClick={() => setSettleOpen(true)}
                  disabled={busy}
                  title="دریافت کل ماندهٔ اقساط آینده، بدون تخفیف"
                  className="rounded-(--r) border border-(--mint)/60 bg-transparent px-2.5 py-1 text-[11.5px] font-semibold text-(--mint) transition-colors hover:bg-(--mint)/10 disabled:cursor-not-allowed disabled:opacity-50"
                >
                  تسویهٔ زودهنگام
                </button>
              )}
              {canWrite && (file.status === "Active" || file.status === "PendingConfirmation") && (
                <button
                  type="button"
                  onClick={() => setInfoCorrectionOpen(true)}
                  disabled={busy}
                  title="اصلاح اطلاعات بیمه‌نامه — تاریخ‌ها، خط بیمه و مشخصات خودرو/ملک، فقط تا پیش از ثبت هر پرداخت"
                  className="inline-flex items-center gap-1 rounded-(--r) border border-(--edge-2) bg-transparent px-2.5 py-1 text-[11.5px] font-semibold text-(--ice-2) transition-colors hover:bg-(--hov) hover:text-(--ice) disabled:cursor-not-allowed disabled:opacity-50"
                >
                  <PencilSimpleIcon size={13} weight="bold" /> اصلاح اطلاعات
                </button>
              )}
              {canWrite &&
                file.status !== "Cancelled" &&
                !file.installments.some((i) => i.paidAmount > 0) && (
                  <button
                    type="button"
                    onClick={openMoneyDialog}
                    disabled={busy}
                    title="اصلاح مبلغ بیمه‌نامه — فقط تا پیش از ثبت هر پرداختی"
                    className="inline-flex items-center gap-1 rounded-(--r) border border-(--edge-2) bg-transparent px-2.5 py-1 text-[11.5px] font-semibold text-(--ice-2) transition-colors hover:bg-(--hov) hover:text-(--ice) disabled:cursor-not-allowed disabled:opacity-50"
                  >
                    <CoinsIcon size={13} weight="bold" /> اصلاح مبلغ
                  </button>
                )}
              {canWrite && (file.status === "Active" || file.status === "PendingConfirmation") && (
                <button
                  type="button"
                  onClick={() => {
                    setCancelError(null);
                    setCancelReason("");
                    setCancelPreview(null);
                    setCancelPreviewLoading(true);
                    setCancelOpen(true);
                    if (payload?.policyId) {
                      api
                        .get<CancelPreviewDto>(`/policies/${payload.policyId}/cancel-preview`)
                        .then((p) => setCancelPreview(p))
                        .catch((err) => setCancelError(err instanceof ApiError ? err.message : "خطا در بارگذاری پیش‌نمایش ابطال"))
                        .finally(() => setCancelPreviewLoading(false));
                    } else {
                      setCancelPreviewLoading(false);
                    }
                  }}
                  disabled={busy}
                  title="ابطال بیمه‌نامه — بیمه‌نامهٔ بدون پرداخت مستقیم ابطال می‌شود؛ پرداخت‌شده از طریق الحاقیه"
                  className="inline-flex items-center gap-1 rounded-(--r) border border-(--ember)/60 bg-transparent px-2.5 py-1 text-[11.5px] font-semibold text-(--ember) transition-colors hover:bg-(--ember)/10 disabled:cursor-not-allowed disabled:opacity-50"
                >
                  <ProhibitIcon size={13} weight="bold" /> ابطال بیمه‌نامه
                </button>
              )}
              {file.status === "Cancelled" && canWrite && file.cancellationReason && (
                <button
                  type="button"
                  onClick={() => {
                    setReopenError(null);
                    setReopenReason("");
                    setRefundReturnedOn(todayIsoLocal());
                    setRefundReturnReferenceNo("");
                    setReopenOpen(true);
                  }}
                  disabled={busy}
                  title="برگشت از ابطال — دلیل برگشت در تاریخچه ثبت می‌شود"
                  className="inline-flex items-center gap-1 rounded-(--r) border border-(--mint)/60 bg-transparent px-2.5 py-1 text-[11.5px] font-semibold text-(--mint) transition-colors hover:bg-(--mint)/10 disabled:cursor-not-allowed disabled:opacity-50"
                >
                  <ArrowCounterClockwiseIcon size={13} weight="bold" /> برگشت از ابطال
                </button>
              )}
            </div>
          </div>
          {file.status === "Cancelled" && file.cancellationReason && (
            <div className="mb-4.5 rounded-(--r-lg) border border-(--ember)/40 bg-(--ember)/8 p-3 text-[12.5px] leading-relaxed text-(--ice-2)">
              <span className="font-semibold text-(--ember)">دلیل ابطال:</span> {file.cancellationReason}
              {file.cancelledAt && (
                <span className="text-(--ice-3)"> — {timeLabel(file.cancelledAt)}</span>
              )}
            </div>
          )}
          <div className="mb-4.5 text-[12.5px] text-(--ice-3)">
            {file.insuranceLineNameFa} —{" "}
            <button type="button" onClick={openCustomer} className="text-(--mint) underline underline-offset-2">
              {file.customerFullName}
            </button>
            {canWrite && file.customerContact && (
              <button
                type="button"
                onClick={() => setCustomerEditOpen(true)}
                title="ویرایش اطلاعات مشتری — نام، موبایل، موبایل اضطراری، آدرس و کد پستی"
                className="ms-2 text-[11.5px] text-(--ice-2) underline underline-offset-2 hover:text-(--ice)"
              >
                ویرایش اطلاعات مشتری
              </button>
            )}
            {" — بازاریاب: "}
            {file.marketerFullName ? (
              <span>{file.marketerFullName}</span>
            ) : (
              <span className="text-(--amber)">تخصیص‌نیافته</span>
            )}
            {canWrite && (
              <button
                type="button"
                onClick={openMarketerDialog}
                className="ms-1.5 text-(--mint) underline underline-offset-2"
              >
                {file.marketerFullName ? "تغییر بازاریاب" : "تخصیص بازاریاب"}
              </button>
            )}
          </div>

          <div className="mb-4.5 grid grid-cols-2 gap-3 sm:grid-cols-3 xl:grid-cols-6">
            <Fig label="حق‌بیمهٔ خالص" value={money(file.netPremium)} />
            <Fig label="عوارض قانونی" value={money(file.levies)} caption="در پورسانت بازاریاب نیست" />
            <Fig label="کارمزد خدمات" value={money(file.serviceFee)} />
            <Fig label="مالیات بر ارزش افزوده" value={money(file.vatAmount)} />
            <Fig label="جمع قابل دریافت" value={money(file.totalReceivable)} />
            <Fig label="پیش‌پرداخت" value={money(file.downPayment)} caption={downPaymentStatusCaption(file)} />
          </div>

          {file.downPaymentDueDate && !file.downPaymentReceived && (
            <div className="mb-4.5 flex items-center gap-2 rounded-(--r-lg) border border-(--amber)/40 bg-(--amber)/10 px-3.5 py-2.5 text-[13px] text-(--amber)">
              <ClockIcon size={17} weight="bold" />
              <span>
                پیش‌پرداخت <b>معوق</b> — تاریخ تعهد:{" "}
                <b className="tabular-nums">{toJalaliDisplay(file.downPaymentDueDate)}</b>
              </span>
            </div>
          )}

          <div className="mb-3 flex flex-wrap items-center gap-2">
            {(
              [
                ["installments", `اقساط (${fa(file.installments.length)})`],
                ["endorsements", `الحاقیه‌ها (${fa(file.endorsements.length)})`],
                ["commissions", `پورسانت (${fa(file.commissions.length)})`],
                ["timeline", `تاریخچه (${fa(file.timeline.length)})`],
                ["preview", "پیش نمایش"],
              ] as const
            ).map(([key, label]) => (
              <button
                key={key}
                type="button"
                onClick={() => setTabSection(key)}
                className={`rounded-full px-3 py-1 text-[11.5px] font-semibold transition-colors ${
                  tabSection === key ? "bg-(--mint) text-(--on-mint)" : "border border-(--edge-2) text-(--ice-3) hover:bg-(--hov)"
                }`}
              >
                {label}
              </button>
            ))}
            {tabSection === "endorsements" && canWrite && file.status === "Active" && (
              <button
                type="button"
                onClick={() => setEndorsementOpen(true)}
                className="ms-auto rounded-(--r) border border-(--mint) bg-(--mint) px-3 py-1.5 text-[11.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105"
              >
                ثبت الحاقیه
              </button>
            )}
          </div>

          {tabSection === "installments" &&
            (file.installments.length === 0 ? (
              <EmptyState
                icon={CalendarBlankIcon}
                title="قسطی ثبت نشده"
                description="برای این بیمه‌نامه هنوز قسطی ایجاد نشده است — از «زمان‌بندی اقساط» می‌توانید اقساط را بسازید."
              />
            ) : (
              <Table>
                <thead>
                  <tr>
                    {["قسط", "سررسید", "تاریخ پرداخت", "مهلت تسویه", "مبلغ", "پرداخت‌شده", "مانده", "وضعیت", ""].map((h) => (
                      <Th key={h}>{h}</Th>
                    ))}
                  </tr>
                </thead>
                <tbody>
                  {file.installments.map((i) => (
                    <Tr key={i.id}>
                      <Td className="py-2.5 !text-[12.5px] font-semibold text-(--ice-2)">
                        {fa(i.seqNo)}
                        {i.isManuallyEdited && (
                          <span className="ms-1.5 rounded-full bg-(--amber)/13 px-1.5 py-0.5 text-[10.5px] font-semibold text-(--amber)">
                            ویرایش‌شده
                          </span>
                        )}
                      </Td>
                      <Td className="py-2.5 !text-[12.5px] text-(--ice-2)">{toJalaliDisplay(i.dueDate)}</Td>
                      <Td className="py-2.5 !text-[12.5px] text-(--ice-2)">{i.paidOn ? toJalaliDisplay(i.paidOn) : <span className="text-(--ice-3)">—</span>}</Td>
                      <Td className="py-2.5 !text-[12.5px] text-(--ice-2)">{toJalaliDisplay(i.settlementDeadline)}</Td>
                      <Td className="py-2.5 !text-[12.5px] text-(--ice-2)">{money(i.amount)}</Td>
                      <Td className="py-2.5 !text-[12.5px] text-(--ice-2)">{money(i.paidAmount)}</Td>
                      <Td className="py-2.5 !text-[12.5px] text-(--ice-2)">{money(i.balance)}</Td>
                      <Td className="py-2.5 !text-[12.5px] text-(--ice-2)">
                        {INSTALLMENT_STATUS_LABEL[i.status] ?? i.status}
                      </Td>
                      <Td className="py-2.5">
                        {i.status !== "Settled" && (
                          <button
                            type="button"
                            onClick={() =>
                              setEditingInstallment({
                                installmentId: i.id,
                                seqNo: i.seqNo,
                                dueDate: i.dueDate,
                                amount: i.amount,
                                status: i.status,
                              })
                            }
                            className="rounded-(--r) border border-(--edge-2) px-2.5 py-1 text-[11.5px] text-(--ice-2) transition-colors hover:bg-(--hov)"
                          >
                            ویرایش
                          </button>
                        )}
                      </Td>
                    </Tr>
                  ))}
                </tbody>
              </Table>
            ))}

          {tabSection === "endorsements" &&
            (file.endorsements.length === 0 ? (
              <EmptyState
                icon={PaperclipIcon}
                title="الحاقیه‌ای ثبت نشده"
                description="برای این بیمه‌نامه هنوز الحاقیه‌ای صادر نشده است."
              />
            ) : (
              <Table>
                <thead>
                  <tr>
                    {["شمارهٔ الحاقیه", "نوع", "تاریخ صدور", "تغییر حق‌بیمه", "تغییر کارمزد", "تغییر عوارض", "توضیح"].map((h) => (
                      <Th key={h}>{h}</Th>
                    ))}
                  </tr>
                </thead>
                <tbody>
                  {file.endorsements.map((e) => (
                    <Tr key={e.id}>
                      <Td className="py-2.5 !text-[12.5px] text-(--ice-2)">{e.endorsementNo}</Td>
                      <Td className="py-2.5 !text-[12.5px] text-(--ice-2)">
                        {ENDORSEMENT_TYPE_LABELS[e.type] ?? e.type}
                      </Td>
                      <Td className="py-2.5 !text-[12.5px] text-(--ice-2)">{toJalaliDisplay(e.issueDate)}</Td>
                      <Td className={`py-2.5 !text-[12.5px] tabular-nums ${e.premiumDelta < 0 ? "text-(--ember)" : "text-(--ice-2)"}`}>
                        {e.premiumDelta === 0 ? "—" : money(e.premiumDelta)}
                      </Td>
                      <Td className={`py-2.5 !text-[12.5px] tabular-nums ${e.serviceFeeDelta < 0 ? "text-(--ember)" : "text-(--ice-2)"}`}>
                        {e.serviceFeeDelta === 0 ? "—" : money(e.serviceFeeDelta)}
                      </Td>
                      <Td className={`py-2.5 !text-[12.5px] tabular-nums ${e.leviesDelta < 0 ? "text-(--ember)" : "text-(--ice-2)"}`}>
                        {e.leviesDelta === 0 ? "—" : money(e.leviesDelta)}
                      </Td>
                      <Td className="py-2.5 !text-[12.5px] text-(--ice-2)">{e.description ?? "—"}</Td>
                    </Tr>
                  ))}
                </tbody>
              </Table>
            ))}

          {tabSection === "commissions" &&
            (file.commissions.length === 0 ? (
              <EmptyState
                icon={CoinsIcon}
                title="سهم پورسانتی ثبت نشده"
                description="برای این بیمه‌نامه هنوز سهم پورسانتی محاسبه نشده است."
              />
            ) : (
              <Table>
                <thead>
                  <tr>
                    {["قسط", "مبلغ", "وضعیت", "تاریخ قابل‌پرداخت‌شدن", "تاریخ پرداخت"].map((h) => (
                      <Th key={h}>{h}</Th>
                    ))}
                  </tr>
                </thead>
                <tbody>
                  {file.commissions.map((c) => (
                    <Tr key={c.id}>
                      <Td className="py-2.5 !text-[12.5px] text-(--ice-2)">
                        {c.installmentSeqNo ? `قسط ${fa(c.installmentSeqNo)}` : "پیش‌پرداخت"}
                      </Td>
                      <Td className="py-2.5 !text-[12.5px] text-(--ice-2)">{money(c.amount)}</Td>
                      <Td className="py-2.5 !text-[12.5px] text-(--ice-2)">{c.status}</Td>
                      <Td className="py-2.5 !text-[12.5px] text-(--ice-2)">{c.eligibleAt ? timeLabel(c.eligibleAt) : "—"}</Td>
                      <Td className="py-2.5 !text-[12.5px] text-(--ice-2)">{c.paidAt ? timeLabel(c.paidAt) : "—"}</Td>
                    </Tr>
                  ))}
                </tbody>
              </Table>
            ))}

          {tabSection === "timeline" &&
            (file.timeline.length === 0 ? (
              <EmptyState
                icon={ClockIcon}
                title="تاریخچه‌ای ثبت نشده"
                description="رخدادهای ثبت‌شدهٔ این بیمه‌نامه اینجا نمایش داده می‌شوند."
              />
            ) : (
              <div className="overflow-hidden rounded-(--r-lg) border border-(--edge) bg-(--pane)">
                {file.timeline.map((t, idx) => (
                  <div key={idx} className="border-t border-(--edge) px-4 py-2.5 text-[12.5px] first:border-t-0">
                    <span className="font-semibold text-(--ice)">{t.actorDisplayName}</span>
                    <span className="text-(--ice-3)"> — {timeLabel(t.occurredAt)} — </span>
                    <span className="text-(--ice-2)">{t.description}</span>
                  </div>
                ))}
              </div>
            ))}

          {tabSection === "preview" && (
            <div>
              <div className="mb-3 flex justify-end">
                <button
                  type="button"
                  onClick={() => window.print()}
                  className="rounded-(--r) border border-(--edge-2) bg-transparent px-2.5 py-1 text-[11.5px] font-semibold text-(--ice-2) transition-colors hover:bg-(--hov) hover:text-(--ice)"
                >
                  چاپ
                </button>
              </div>
              <div className="policy-print-area rounded-(--r-lg) border border-(--edge) bg-(--pane) p-5 text-[13px] text-(--ice-2)">
                <div className="mb-4 flex items-center justify-between border-b border-(--edge) pb-3">
                  <div>
                    <div className="text-lg font-extrabold text-(--ice)">بیمه نامهٔ {fa(file.policyNumber)}</div>
                    <div className="text-(--ice-3)">{file.insuranceLineNameFa}</div>
                  </div>
                  <StatusBadge tone={STATUS_TONE[file.status] ?? "neutral"}>{STATUS_LABEL[file.status] ?? file.status}</StatusBadge>
                </div>

                <div className="mb-4 grid grid-cols-2 gap-x-6 gap-y-2.5 sm:grid-cols-3">
                  <PreviewRow label="بیمه گذار" value={file.customerFullName} />
                  <PreviewRow label="تاریخ صدور" value={toJalaliDisplay(file.issueDate)} />
                  <PreviewRow label="تاریخ شروع" value={toJalaliDisplay(file.startDate)} />
                  <PreviewRow label="تاریخ پایان" value={toJalaliDisplay(file.endDate)} />
                  <PreviewRow label="بیمه گر" value={file.insurerName ?? "—"} />
                  <PreviewRow label="بازاریاب" value={file.marketerFullName ?? "—"} />
                </div>

                {(file.vehiclePlate || file.vehicleType || file.vehicleChassis) && (
                  <div className="mb-4">
                    <div className="mb-1.5 text-[11.5px] font-semibold text-(--ice-3)">مشخصات خودرو</div>
                    <div className="grid grid-cols-2 gap-x-6 gap-y-2.5 sm:grid-cols-3">
                      <PreviewRow label="پلاک" value={file.vehiclePlate ?? "—"} />
                      <PreviewRow label="نوع خودرو" value={file.vehicleType ?? "—"} />
                      <PreviewRow label="سال ساخت" value={file.vehicleManufactureYear ? fa(file.vehicleManufactureYear) : "—"} />
                      <PreviewRow label="شماره شاسی" value={file.vehicleChassis ?? "—"} />
                      <PreviewRow label="شماره موتور" value={file.vehicleEngineNumber ?? "—"} />
                      <PreviewRow label="VIN" value={file.vehicleVin ?? "—"} />
                    </div>
                  </div>
                )}

                {(file.propertyAddress || file.occupationTitle) && (
                  <div className="mb-4">
                    <div className="mb-1.5 text-[11.5px] font-semibold text-(--ice-3)">مشخصات ملک / شغل</div>
                    <div className="grid grid-cols-2 gap-x-6 gap-y-2.5 sm:grid-cols-3">
                      {file.propertyAddress && <PreviewRow label="نشانی محل" value={file.propertyAddress} />}
                      {file.propertyPostalCode && <PreviewRow label="کد پستی" value={file.propertyPostalCode} />}
                      {file.occupationTitle && <PreviewRow label="شغل بیمه شده" value={file.occupationTitle} />}
                    </div>
                  </div>
                )}

                <div className="mb-1.5 text-[11.5px] font-semibold text-(--ice-3)">مبالغ</div>
                <div className="grid grid-cols-2 gap-x-6 gap-y-2.5 sm:grid-cols-3">
                  <PreviewRow label="حق بیمهٔ خالص" value={money(file.netPremium)} />
                  <PreviewRow label="عوارض قانونی" value={money(file.levies)} />
                  <PreviewRow label="کارمزد خدمات" value={money(file.serviceFee)} />
                  <PreviewRow label="مالیات بر ارزش افزوده" value={money(file.vatAmount)} />
                  <PreviewRow label="جمع قابل دریافت" value={money(file.totalReceivable)} />
                  <PreviewRow label="پیش پرداخت" value={money(file.downPayment)} />
                  <PreviewRow label="تعداد اقساط" value={fa(file.installmentCount)} />
                </div>
              </div>
            </div>
          )}
        </>
      )}

      {endorsementOpen && file && (
        <EndorsementDialog
          policyId={file.policyId}
          policyNumber={file.policyNumber}
          policyStatus={file.status}
          isInstallment={file.installments.length > 0}
          hasOpenInstallments={file.installments.some((i) => i.status !== "Settled")}
          rowVersion={file.rowVersion}
          initialType={endorsementInitialType}
          onClose={() => {
            setEndorsementOpen(false);
            setEndorsementInitialType(undefined);
          }}
          onSaved={(t) => {
            load();
            if (t === "CancelPolicy") setNotice("ابطال بیمه‌نامه با الحاقیه ثبت شد.");
            else setNotice("الحاقیه ثبت شد.");
          }}
        />
      )}

      {editingInstallment && (
        <EditInstallmentDialog
          target={editingInstallment}
          onClose={() => setEditingInstallment(null)}
          onSaved={load}
        />
      )}

      {customerEditOpen && file?.customerContact && (
        <PolicyCustomerEditDialog
          policyId={file.policyId}
          policyNumber={file.policyNumber}
          contact={file.customerContact}
          onClose={() => setCustomerEditOpen(false)}
          onSaved={() => {
            setCustomerEditOpen(false);
            setNotice("اطلاعات مشتری ویرایش شد.");
            load();
          }}
        />
      )}

      {infoCorrectionOpen && file && (
        <PolicyInfoCorrectionDialog
          policyId={file.policyId}
          policyNumber={file.policyNumber}
          issueDate={file.issueDate}
          startDate={file.startDate}
          endDate={file.endDate}
          insuranceLineId={file.insuranceLineId ?? null}
          requiresVehicle={file.requiresVehicle ?? false}
          requiresProperty={file.requiresProperty ?? false}
          requiresOccupation={file.requiresOccupation ?? false}
          vehicle={file.vehicleDetails ?? null}
          property={file.propertyDetails ?? null}
          onClose={() => setInfoCorrectionOpen(false)}
          onSaved={() => {
            setInfoCorrectionOpen(false);
            setNotice("اطلاعات بیمه‌نامه اصلاح شد.");
            load();
          }}
        />
      )}

      <Dialog.Root open={moneyOpen} onOpenChange={(open) => !open && !savingMoney && setMoneyOpen(false)}>
        <Dialog.Portal>
          <Dialog.Overlay className="fixed inset-0 z-[60] bg-black/55" />
          <Dialog.Content className="fixed inset-0 z-[60] overflow-y-auto">
            <div className="grid min-h-full place-items-center p-5">
              <div className="w-full max-w-[440px] rounded-(--r-lg) border border-(--edge-2) bg-(--slate) p-5.5 shadow-[var(--sh)]">
              <Dialog.Title className="mb-1.5 text-[15px] font-bold text-(--ice)">اصلاح مبلغ بیمه‌نامه</Dialog.Title>
              <Dialog.Description className="text-[13px] leading-relaxed text-(--ice-2)">
                حق بیمه یا کارمزد اشتباه را درست کنید. مالیات و مبلغ کل از نو حساب می‌شوند و اقساط باز
                — اگر ساخته شده باشند — به نسبت مبلغ جدید بازمی‌گردند. این اصلاح فقط تا پیش از ثبت هر
                پرداختی ممکن است و با دلیل در تاریخچهٔ پرونده می‌ماند.
              </Dialog.Description>
              <div className="mt-3.5 grid gap-3 sm:grid-cols-2">
                <label className="block">
                  <span className="mb-1.5 block text-[11.5px] text-(--ice-3)">حق بیمه (تومان)</span>
                  <MoneyInput value={moneyNet} onChange={setMoneyNet} placeholder="۰" />
                </label>
                <label className="block">
                  <span className="mb-1.5 block text-[11.5px] text-(--ice-3)">کارمزد (تومان)</span>
                  <MoneyInput value={moneyFee} onChange={setMoneyFee} placeholder="۰" />
                </label>
                <label className="block">
                  <span className="mb-1.5 block text-[11.5px] text-(--ice-3)">عوارض (تومان)</span>
                  <MoneyInput value={moneyLevies} onChange={setMoneyLevies} placeholder="۰" />
                </label>
                <div className="block">
                  <span className="mb-1.5 block text-[11.5px] text-(--ice-3)">مبلغ کل فعلی</span>
                  <div className="rounded-(--r) border border-(--edge-2) bg-(--pane) px-3 py-2 text-[13.5px] tabular-nums text-(--ice-3)">
                    {money(file?.totalReceivable ?? 0)} تومان
                  </div>
                </div>
              </div>
              <textarea
                value={moneyReason}
                onChange={(e) => setMoneyReason(e.target.value)}
                rows={2}
                maxLength={200}
                placeholder="دلیل اصلاح (الزامی) — مثلاً: اشتباه در ورود مبلغ حق بیمه"
                className="mt-3 w-full rounded-(--r) border border-(--edge-2) bg-(--pane) px-3 py-2 text-[13px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
              />
              <ErrorBanner message={moneyError} className="mt-3 text-[12px]" />
              <div className="mt-5 flex justify-end gap-2">
                <button type="button" onClick={() => setMoneyOpen(false)} disabled={savingMoney} className="rounded-(--r) border border-(--edge-2) px-4 py-2 text-[12.5px] font-semibold text-(--ice-2) disabled:opacity-50">انصراف</button>
                <button
                  type="button"
                  onClick={() => void saveMoney()}
                  disabled={savingMoney || !moneyReason.trim() || !moneyNet}
                  className="rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) disabled:cursor-not-allowed disabled:opacity-50"
                >
                  {savingMoney ? "در حال ذخیره…" : "ذخیره"}
                </button>
              </div>
            </div>
            </div>
          </Dialog.Content>
        </Dialog.Portal>
      </Dialog.Root>

      <Dialog.Root open={editNumberOpen} onOpenChange={(open) => !open && !savingNumber && setEditNumberOpen(false)}>
        <Dialog.Portal>
          <Dialog.Overlay className="fixed inset-0 z-[60] bg-black/55" />
          <Dialog.Content className="fixed inset-0 z-[60] overflow-y-auto">
            <div className="grid min-h-full place-items-center p-5">
              <div className="w-full max-w-[410px] rounded-(--r-lg) border border-(--edge-2) bg-(--slate) p-5.5 shadow-[var(--sh)]">
              <Dialog.Title className="mb-1.5 text-[15px] font-bold text-(--ice)">ویرایش شمارهٔ بیمه‌نامه</Dialog.Title>
              <Dialog.Description className="text-[13px] leading-relaxed text-(--ice-2)">
                شمارهٔ جدید و دلیل اصلاح را وارد کنید. اسناد صادر‌شده با شمارهٔ قبلی می‌مانند؛ تغییر با دلیل در
                تاریخچهٔ پرونده ثبت می‌شود و شمارهٔ تکراری پذیرفته نمی‌شود.
              </Dialog.Description>
              <input
                value={numberInput}
                onChange={(e) => setNumberInput(e.target.value)}
                placeholder="شمارهٔ بیمه‌نامه"
                className="mt-3.5 w-full rounded-(--r) border border-(--edge-2) bg-(--pane) px-3 py-2 text-[13px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
              />
              <textarea
                value={numberReason}
                onChange={(e) => setNumberReason(e.target.value)}
                rows={2}
                maxLength={200}
                placeholder="دلیل اصلاح (الزامی) — مثلاً: اشتباه تایپی در صدور"
                className="mt-2.5 w-full rounded-(--r) border border-(--edge-2) bg-(--pane) px-3 py-2 text-[13px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
              />
              <ErrorBanner message={numberError} className="mt-3 text-[12px]" />
              <div className="mt-5 flex justify-end gap-2">
                <button type="button" onClick={() => setEditNumberOpen(false)} disabled={savingNumber} className="rounded-(--r) border border-(--edge-2) px-4 py-2 text-[12.5px] font-semibold text-(--ice-2) disabled:opacity-50">انصراف</button>
                <button
                  type="button"
                  onClick={() => void saveNumber()}
                  disabled={savingNumber || !numberInput.trim() || !numberReason.trim()}
                  className="rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) disabled:cursor-not-allowed disabled:opacity-50"
                >
                  {savingNumber ? "در حال ذخیره…" : "ذخیره"}
                </button>
              </div>
            </div>
            </div>
          </Dialog.Content>
        </Dialog.Portal>
      </Dialog.Root>

      <Dialog.Root open={marketerOpen} onOpenChange={(open) => !open && !savingMarketer && setMarketerOpen(false)}>
        <Dialog.Portal>
          <Dialog.Overlay className="fixed inset-0 z-[60] bg-black/55" />
          <Dialog.Content className="fixed inset-0 z-[60] overflow-y-auto">
            <div className="grid min-h-full place-items-center p-5">
              <div className="w-full max-w-[430px] rounded-(--r-lg) border border-(--edge-2) bg-(--slate) p-5.5 shadow-[var(--sh)]">
              <Dialog.Title className="mb-1.5 text-[15px] font-bold text-(--ice)">تخصیص بازاریاب</Dialog.Title>
              <Dialog.Description className="text-[13px] leading-relaxed text-(--ice-2)">
                بازاریابِ این بیمه‌نامه را انتخاب کنید. سهم‌های پورسانتِ پرداخت‌نشده با نرخ فعالِ
                بازاریاب جدید بازمحاسبه می‌شوند؛ پس از پرداخت پورسانت، تغییر تخصیص ممکن نیست.
              </Dialog.Description>
              <select
                value={marketerSelection}
                onChange={(e) => setMarketerSelection(e.target.value)}
                disabled={marketerOptions === null || savingMarketer}
                className="mt-3.5 w-full rounded-(--r) border border-(--edge-2) bg-(--pane) px-3 py-2 text-[13px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30 disabled:opacity-60"
              >
                <option value="">بدون بازاریاب</option>
                {marketerOptions?.map((m) => (
                  <option key={m.id} value={m.id}>
                    {m.fullName}
                    {m.ratePercent === null ? " — بدون نرخ برای این رشته" : ` — ${fa(m.ratePercent)}٪`}
                  </option>
                ))}
              </select>
              {marketerOptions === null && !marketerError && (
                <div className="mt-2 text-[11.5px] text-(--ice-3)">در حال بارگذاری…</div>
              )}
              {marketerSelection !== "" &&
                marketerOptions?.find((m) => m.id === marketerSelection)?.ratePercent === null && (
                  <p className="mt-2 text-[11.5px] text-(--amber)">
                    برای این بازاریاب در این رشته نرخ پورسانت تعریف نشده است؛ ابتدا نرخ را در
                    «بازاریاب‌ها و پورسانت» ثبت کنید.
                  </p>
                )}
              <ErrorBanner message={marketerError} className="mt-3 text-[12px]" />
              <div className="mt-5 flex justify-end gap-2">
                <button
                  type="button"
                  onClick={() => setMarketerOpen(false)}
                  disabled={savingMarketer}
                  className="rounded-(--r) border border-(--edge-2) px-4 py-2 text-[12.5px] font-semibold text-(--ice-2) disabled:opacity-50"
                >
                  انصراف
                </button>
                <button
                  type="button"
                  onClick={() => void saveMarketer()}
                  disabled={
                    savingMarketer ||
                    marketerOptions === null ||
                    (marketerSelection !== "" &&
                      marketerOptions.find((m) => m.id === marketerSelection)?.ratePercent === null)
                  }
                  className="rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) disabled:cursor-not-allowed disabled:opacity-50"
                >
                  {savingMarketer ? "در حال ذخیره…" : "ذخیره"}
                </button>
              </div>
            </div>
            </div>
          </Dialog.Content>
        </Dialog.Portal>
      </Dialog.Root>

      <SlideOver
        open={settleOpen}
        onOpenChange={setSettleOpen}
        title="تسویهٔ زودهنگام"
        subtitle={file ? `${file.policyNumber} · ${file.customerFullName}` : undefined}
        footer={
          <div className="flex justify-between gap-2">
            <button
              type="button"
              onClick={() => setSettleOpen(false)}
              className="rounded-(--r) border border-(--edge-2) px-4 py-2 text-[12.5px] font-semibold text-(--ice-2)"
            >
              انصراف
            </button>
            <button
              type="button"
              disabled={downPaymentBlocksSettlement || settlementTotal <= 0}
              onClick={() => {
                setSettleOpen(false);
                setSettlePaying(true);
              }}
              className="rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105 disabled:cursor-not-allowed disabled:opacity-50"
            >
              ثبت دریافت تسویه
            </button>
          </div>
        }
      >
        {downPaymentBlocksSettlement && (
          <div className="mb-3 rounded-(--r) border border-(--amber)/40 bg-(--amber)/10 px-3 py-2 text-[12px] text-(--amber)">
            ابتدا پیش‌پرداخت این بیمه‌نامه باید دریافت شود؛ پیش‌پرداخت رسید جداگانه دارد و در
            ماندهٔ اقساط محاسبه نمی‌شود.
          </div>
        )}
        <div className="mb-1.5 text-[11.5px] text-(--ice-3)">
          {fa(unsettledInstallments.length)} قسط تسویه‌نشده — بدون تخفیف، کل ماندهٔ اقساط آینده
        </div>
        <div className="overflow-hidden rounded-(--r) border border-(--edge)">
          {unsettledInstallments.map((i) => (
            <div
              key={i.id}
              className="flex items-center justify-between border-t border-(--edge) px-3 py-2 text-[12.5px] first:border-t-0"
            >
              <span className="text-(--ice-3)">
                قسط {fa(i.seqNo)} — {toJalaliDisplay(i.dueDate)}
              </span>
              <span className="tabular-nums font-semibold text-(--ice)">{money(i.balance)}</span>
            </div>
          ))}
        </div>
        <div className="mt-3 flex items-center justify-between rounded-(--r) border border-(--mint)/40 bg-(--mint)/10 px-3 py-2">
          <span className="text-[12.5px] font-semibold text-(--mint)">مبلغ تسویه</span>
          <span className="tabular-nums text-[15px] font-extrabold text-(--mint)">
            {money(settlementTotal)} تومان
          </span>
        </div>
      </SlideOver>

      {settlePaying && unsettledInstallments[0] && file && (
        <RecordPaymentDialog
          installmentId={unsettledInstallments[0].id}
          customerFullName={file.customerFullName}
          suggestedAmount={settlementTotal}
          // The server's default split walks every unsettled installment of the CUSTOMER, so pin the
          // exact list the panel showed; otherwise an older policy of the same customer absorbs part
          // of the money and this policy stays partially unpaid.
          allocations={unsettledInstallments.map((i) => ({ installmentId: i.id, amount: i.balance }))}
          onClose={() => setSettlePaying(false)}
          onRecorded={() => {
            setSettlePaying(false);
            load();
          }}
        />
      )}

      <Dialog.Root open={cancelOpen} onOpenChange={(open) => !open && !cancelling && setCancelOpen(false)}>
        <Dialog.Portal>
          <Dialog.Overlay className="fixed inset-0 z-[60] bg-black/55" />
          <Dialog.Content className="fixed inset-0 z-[60] overflow-y-auto">
            <div className="grid min-h-full place-items-center p-5">
              <div className="w-full max-w-[460px] rounded-(--r-lg) border border-(--edge-2) bg-(--slate) p-5.5 shadow-[var(--sh)]">
              <Dialog.Title className="mb-1.5 text-[15px] font-bold text-(--ice)">ابطال بیمه‌نامه</Dialog.Title>
              <Dialog.Description className="text-[13px] leading-relaxed text-(--ice-2)">
                {cancelPreviewLoading
                  ? "در حال بررسی امکان ابطال…"
                  : cancelPreview && !cancelPreview.canCancelDirectly
                    ? cancelPreview.blocker ?? "این بیمه‌نامه پرداخت دارد؛ ابطال از طریق الحاقیه انجام می‌شود."
                    : `آیا از ابطال بیمه‌نامهٔ «${file ? fa(file.policyNumber) : ""}» مطمئن هستید؟`}
              </Dialog.Description>

              {cancelPreview && (
                <div className="mt-3 rounded-(--r) border border-(--edge) bg-(--pane) p-3 text-[12px] tabular-nums text-(--ice-2)">
                  <div>وصول‌شده از مشتری: {money(cancelPreview.collected)} تومان</div>
                  <div>مدت سپری‌شده: {fa(cancelPreview.elapsedMonths)} از {fa(cancelPreview.totalMonths)} ماه</div>
                  <div>سهم مدت سپری‌شده: {money(cancelPreview.elapsedPremium)} تومان</div>
                  <div className="font-semibold text-(--ember)">بدهی مشتری پس از ابطال: {money(cancelPreview.receivableDebt)} تومان</div>
                </div>
              )}

              {cancelPreview?.canCancelDirectly && (
                <textarea
                  value={cancelReason}
                  onChange={(e) => setCancelReason(e.target.value)}
                  rows={2}
                  maxLength={300}
                  placeholder="دلیل ابطال (الزامی) — مثلاً: انصراف مشتری پیش از پرداخت"
                  className="mt-3 w-full rounded-(--r) border border-(--edge-2) bg-(--pane) px-3 py-2 text-[13px] text-(--ice) outline-none focus-visible:ring-2 focus-visible:ring-(--ember)/30 focus:border-(--ember)"
                />
              )}
              <ErrorBanner message={cancelError} className="mt-3 text-[12px]" />
              <div className="mt-5 flex justify-end gap-2">
                <button type="button" onClick={() => setCancelOpen(false)} disabled={cancelling} className="rounded-(--r) border border-(--edge-2) px-4 py-2 text-[12.5px] font-semibold text-(--ice-2) disabled:opacity-50">انصراف</button>
                {cancelPreview?.canCancelDirectly ? (
                  <button
                    type="button"
                    onClick={() => void cancelPolicy()}
                    disabled={cancelling || !cancelReason.trim() || cancelPreviewLoading}
                    className="rounded-(--r) border border-(--ember) bg-(--ember) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) disabled:cursor-not-allowed disabled:opacity-50"
                  >
                    {cancelling ? "در حال ابطال…" : "ابطال بیمه‌نامه"}
                  </button>
                ) : (
                  <button
                    type="button"
                    onClick={() => {
                      setCancelOpen(false);
                      setEndorsementInitialType("CancelPolicy");
                      setEndorsementOpen(true);
                    }}
                    disabled={cancelPreviewLoading}
                    className="rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) disabled:cursor-not-allowed disabled:opacity-50"
                  >
                    ابطال با ثبت الحاقیه
                  </button>
                )}
              </div>
            </div>
            </div>
          </Dialog.Content>
        </Dialog.Portal>
      </Dialog.Root>

      <Dialog.Root open={reopenOpen} onOpenChange={(open) => !open && !reopening && setReopenOpen(false)}>
        <Dialog.Portal>
          <Dialog.Overlay className="fixed inset-0 z-[60] bg-black/55" />
          <Dialog.Content className="fixed inset-0 z-[60] overflow-y-auto">
            <div className="grid min-h-full place-items-center p-5">
              <div className="w-full max-w-[410px] rounded-(--r-lg) border border-(--edge-2) bg-(--slate) p-5.5 shadow-[var(--sh)]">
              <Dialog.Title className="mb-1.5 text-[15px] font-bold text-(--ice)">برگشت از ابطال</Dialog.Title>
              <Dialog.Description className="text-[13px] leading-relaxed text-(--ice-2)">
                بیمه‌نامهٔ «{file ? fa(file.policyNumber) : ""}» به وضعیت پیش از ابطال برمی‌گردد، اقساط باز
                به مبلغ پیش از ابطال و سهم‌های پورسانتِ کسرشده به وضعیت درست خود برمی‌گردند. اگر مبلغی
                بابت مطالبهٔ این بیمه‌نامه وصول شده باشد، برگشت ممکن نیست.
              </Dialog.Description>
              {file?.cancellationRefund && (
                <div className="mt-3 rounded-(--r) border border-(--amber)/40 bg-(--amber)/10 p-3 text-[12px] leading-relaxed text-(--ice-2)">
                  <div>
                    این ابطال <b className="tabular-nums">{money(file.cancellationRefund.amount)}</b> تومان
                    برگشت وجه به مشتری داشته است
                    {file.cancellationRefund.fundName ? ` از «${file.cancellationRefund.fundName}»` : ""}
                    {" "}در {toJalaliDisplay(file.cancellationRefund.paidOn)}. برگشت از ابطال فقط وقتی ثبت
                    می‌شود که مشتری این مبلغ را برگردانده باشد.
                  </div>
                  <label className="mt-2 mb-1 block text-[11.5px] text-(--ice-3)">
                    تاریخ دریافت مبلغ برگشتی از مشتری (الزامی)
                  </label>
                  <JalaliDateField value={refundReturnedOn} onChange={setRefundReturnedOn} />
                  <input
                    value={refundReturnReferenceNo}
                    onChange={(e) => setRefundReturnReferenceNo(e.target.value)}
                    maxLength={60}
                    placeholder="شمارهٔ مرجع دریافت برگشتی (اختیاری)"
                    className="mt-2 w-full rounded-(--r) border border-(--edge-2) bg-(--pane) px-3 py-2 text-[13px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
                  />
                </div>
              )}
              <textarea
                value={reopenReason}
                onChange={(e) => setReopenReason(e.target.value)}
                rows={2}
                maxLength={300}
                placeholder="دلیل برگشت از ابطال (الزامی)"
                className="mt-3 w-full rounded-(--r) border border-(--edge-2) bg-(--pane) px-3 py-2 text-[13px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
              />
              <ErrorBanner message={reopenError} className="mt-3 text-[12px]" />
              <div className="mt-5 flex justify-end gap-2">
                <button type="button" onClick={() => setReopenOpen(false)} disabled={reopening} className="rounded-(--r) border border-(--edge-2) px-4 py-2 text-[12.5px] font-semibold text-(--ice-2) disabled:opacity-50">انصراف</button>
                <button
                  type="button"
                  onClick={() => void reopenPolicy()}
                  disabled={reopening || !reopenReason.trim() || (!!file?.cancellationRefund && !refundReturnedOn)}
                  className="rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) disabled:cursor-not-allowed disabled:opacity-50"
                >
                  {reopening ? "در حال برگشت…" : "برگشت از ابطال"}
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

function PreviewRow({ label, value }: { label: string; value: string }) {
  return (
    <div>
      <div className="text-[11px] text-(--ice-3)">{label}</div>
      <div className="font-semibold text-(--ice)">{value}</div>
    </div>
  );
}

function Fig({ label, value, caption }: { label: string; value: string; caption?: ReactNode }) {
  return (
    <div className="rounded-(--r-lg) border border-(--edge) bg-(--pane) p-3.5">
      <div className="mb-1 text-[10.5px] tracking-[0.16em] text-(--ice-3)">{label}</div>
      <div className="text-[20px] font-extrabold tracking-tight text-(--ice)">{value}</div>
      {caption && <div className="mt-1.5 text-[11.5px] font-semibold">{caption}</div>}
    </div>
  );
}

/** < 40-character caption for the پیش‌پرداخت figure: the received/unpaid state, shown only when a
 * figure belongs (DP defined) and distinct from the amber banner just below for the deferred case. */
function downPaymentStatusCaption(file: PolicyFileDto): ReactNode | undefined {
  if (file.downPayment <= 0) return undefined;
  if (file.downPaymentReceived) {
    return <span className="text-(--mint)">دریافت‌شده ✓</span>;
  }
  if (file.downPaymentDueDate) {
    return undefined; // the banner below already spells the deferred state out
  }
  return <span className="text-(--ice-3)">دریافت‌نشده</span>;
}
