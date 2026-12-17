import { useEffect, useState } from "react";
import * as Dialog from "@radix-ui/react-dialog";
import { api, ApiError, errorMessage } from "../../lib/api";
import { fa, money } from "../../lib/persian";
import { todayIsoLocal, toJalaliDisplay } from "../../lib/jalali";
import { JalaliDateField } from "../../components/JalaliDateField";
import { MoneyInput } from "../../components/MoneyInput";
import { ErrorBanner } from "../../components/ErrorState";
import { KeyboardHint } from "../../components/KeyboardHint";
import { focusFirstField, useEnterNavigation } from "../../lib/enterNavigation";

/** The wire codes the server stores (Aqsat.Application.Endorsements.EndorsementTypes). */
export const ENDORSEMENT_TYPE_LABELS: Record<string, string> = {
  PremiumIncrease: "افزایش حق بیمه",
  PremiumDecrease: "کاهش حق بیمه",
  ServiceFeeIncrease: "افزایش کارمزد",
  ServiceFeeDecrease: "کاهش کارمزد",
  InformationCorrection: "اصلاح اطلاعات (بدون اثر مالی)",
  CancelPolicy: "ابطال بیمه‌نامه",
};

const INSTALLMENT_STATUS_LABEL: Record<string, string> = {
  Unpaid: "پرداخت‌نشده",
  Partial: "پرداخت جزئی",
  Settled: "تسویه‌شده",
};

interface CashBoxDto {
  id: string;
  name: string;
  isActive: boolean;
}

interface BankAccountDto {
  id: string;
  bankName: string;
  accountNumber: string;
  isActive: boolean;
}

interface PreviewMoney {
  netPremium: number;
  serviceFee: number;
  levies: number;
  vatAmount: number;
  totalReceivable: number;
}

interface PreviewInstallment {
  id: string;
  seqNo: number;
  amountBefore: number;
  amountAfter: number;
  paidAmount: number;
  statusAfter: string;
}

interface PreviewResult {
  id: string;
  endorsementNo: string;
  type: string;
  issueDate: string;
  premiumDelta: number;
  serviceFeeDelta: number;
  leviesDelta: number;
  description: string;
  before: PreviewMoney;
  after: PreviewMoney;
  installments: PreviewInstallment[];
  commissionBefore: { marketerTotal: number; agencyTotal: number; agencyReleasedTotal: number };
  commissionAfter: { marketerTotal: number; agencyTotal: number; agencyReleasedTotal: number };
  warnings: string[];
  refundAmount: number;
  collected: number;
  suggestedRefund: number;
  elapsedMonths: number;
  totalMonths: number;
  elapsedPremium: number;
  receivableDebt: number;
}

const PREMIUM_TYPES = new Set(["PremiumIncrease", "PremiumDecrease"]);
const FEE_TYPES = new Set(["ServiceFeeIncrease", "ServiceFeeDecrease"]);

/**
 * ثبت الحاقیه — the form never predicts the ledger locally: it posts the exact request to
 * .../endorsements/preview and shows the server's plan (new money, every changed installment, both
 * commission totals). Saving posts the same body, so what the operator confirmed is what is
 * written. Decrease types take a positive magnitude and the sign comes from the type; levies have
 * their own +/− toggle because no endorsement type encodes their direction.
 */
export function EndorsementDialog({
  policyId,
  policyNumber,
  policyStatus,
  isInstallment,
  hasOpenInstallments,
  rowVersion,
  initialType,
  onClose,
  onSaved,
}: {
  policyId: string;
  policyNumber: string;
  policyStatus: string;
  isInstallment: boolean;
  hasOpenInstallments: boolean;
  rowVersion: string | null;
  initialType?: string;
  onClose: () => void;
  onSaved: (type?: string) => void;
}) {
  const onKeyDown = useEnterNavigation();
  const [type, setType] = useState(initialType ?? "PremiumIncrease");
  const [issueDate, setIssueDate] = useState(todayIsoLocal());
  const [endorsementNo, setEndorsementNo] = useState("");
  const [description, setDescription] = useState("");
  const [premium, setPremium] = useState("");
  const [serviceFee, setServiceFee] = useState("");
  const [levies, setLevies] = useState("");
  const [leviesSign, setLeviesSign] = useState<1 | -1>(1);
  const [refundAmount, setRefundAmount] = useState("");
  const [refundPaidOn, setRefundPaidOn] = useState(todayIsoLocal());
  const [refundMethodType, setRefundMethodType] = useState<"Cash" | "BankTransfer">("Cash");
  const [refundCashBoxId, setRefundCashBoxId] = useState("");
  const [refundBankAccountId, setRefundBankAccountId] = useState("");
  const [refundReferenceNo, setRefundReferenceNo] = useState("");
  const [cashBoxes, setCashBoxes] = useState<CashBoxDto[]>([]);
  const [bankAccounts, setBankAccounts] = useState<BankAccountDto[]>([]);
  const [preview, setPreview] = useState<PreviewResult | null>(null);
  const [previewing, setPreviewing] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const isInformation = type === "InformationCorrection";
  const isCancel = type === "CancelPolicy";
  const premiumMagnitude = Number(premium || 0);
  const feeMagnitude = Number(serviceFee || 0);
  const leviesMagnitude = Number(levies || 0);

  const premiumDelta =
    type === "PremiumIncrease" ? premiumMagnitude : type === "PremiumDecrease" ? -premiumMagnitude : 0;
  const serviceFeeDelta =
    type === "ServiceFeeIncrease" ? feeMagnitude : type === "ServiceFeeDecrease" ? -feeMagnitude : 0;
  const leviesDelta = isInformation || isCancel ? 0 : leviesMagnitude * leviesSign;
  const hasMoneyDelta = premiumDelta !== 0 || serviceFeeDelta !== 0 || leviesDelta !== 0;
  const affectsInstallments = isCancel ? true : isInstallment && hasMoneyDelta;
  const refundMagnitude = Number(refundAmount || 0);

  const formValid =
    description.trim().length >= 3 &&
    issueDate !== "" &&
    // برگشتی صفر مجاز است: پولی جابه‌جا نمی‌شود، پس صندوق/حساب هم لازم نیست.
    (isCancel
      ? refundMagnitude >= 0 &&
        refundPaidOn !== "" &&
        (refundMagnitude === 0 ||
          (refundMethodType === "Cash"
            ? cashBoxes.filter((b) => b.isActive).length <= 1 || refundCashBoxId !== ""
            : refundBankAccountId !== ""))
      : isInformation
        ? true
        : hasMoneyDelta);

  useEffect(() => {
    if (!isCancel) return;
    api
      .get<CashBoxDto[]>("/settings/cash-and-bank/cash-boxes")
      .then((list) => {
        setCashBoxes(list);
        const active = list.filter((b) => b.isActive);
        if (active.length === 1) setRefundCashBoxId(active[0].id);
      })
      .catch((err) => setError(errorMessage(err, "بارگذاری فهرست صندوق‌ها ناموفق بود.")));
    api
      .get<BankAccountDto[]>("/settings/cash-and-bank/bank-accounts")
      .then(setBankAccounts)
      .catch((err) => setError(errorMessage(err, "بارگذاری فهرست حساب‌های بانکی ناموفق بود.")));
  }, [isCancel]);

  function invalidate() {
    setPreview(null);
    setError(null);
  }

  function buildBody() {
    return {
      type,
      issueDate,
      endorsementNo: endorsementNo.trim() === "" ? null : endorsementNo.trim(),
      premiumDelta: isCancel ? 0 : premiumDelta,
      serviceFeeDelta: isCancel ? 0 : serviceFeeDelta,
      leviesDelta: isCancel ? 0 : leviesDelta,
      affectsInstallments,
      description: description.trim(),
      rowVersion,
      ...(isCancel
        ? {
            refundAmount: refundMagnitude,
            refundPaidOn,
            refundMethodType,
            refundCashBoxId: refundMethodType === "Cash" && refundCashBoxId ? refundCashBoxId : null,
            refundBankAccountId:
              refundMethodType === "BankTransfer" && refundBankAccountId ? refundBankAccountId : null,
            refundReferenceNo: refundReferenceNo.trim() === "" ? null : refundReferenceNo.trim(),
          }
        : {}),
    };
  }

  async function runPreview() {
    setPreviewing(true);
    setError(null);
    try {
      const result = await api.post<PreviewResult>(`/policies/${policyId}/endorsements/preview`, buildBody());
      setPreview(result);
    } catch (err) {
      setPreview(null);
      setError(err instanceof ApiError ? err.message : "پیش‌نمایش الحاقیه ناموفق بود.");
    } finally {
      setPreviewing(false);
    }
  }

  async function save() {
    setSaving(true);
    setError(null);
    try {
      await api.post(`/policies/${policyId}/endorsements`, buildBody());
      onSaved(type);
      onClose();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "ثبت الحاقیه ناموفق بود.");
    } finally {
      setSaving(false);
    }
  }

  const inactive = policyStatus !== "Active";
  const installmentBlocked = isInstallment && hasMoneyDelta && !hasOpenInstallments && !isCancel;

  return (
    <Dialog.Root open onOpenChange={(open) => !open && !saving && onClose()}>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-[60] bg-black/55" />
        <Dialog.Content
          className="fixed inset-0 z-[60] grid place-items-center p-4"
          onOpenAutoFocus={(event) => {
            // فوکوس روی اولین فیلد (نوع الحاقیه) تا اولین Enter پنل را نبندد.
            if (focusFirstField(event.currentTarget as HTMLElement)) event.preventDefault();
          }}
        >
          <div
            onKeyDown={onKeyDown}
            className="max-h-[90vh] w-full max-w-[760px] overflow-y-auto rounded-(--r-lg) border border-(--edge-2) bg-(--slate) p-5 shadow-[var(--sh)]"
          >
            <Dialog.Title className="mb-1 text-[15px] font-bold text-(--ice)">
              ثبت الحاقیه — {fa(policyNumber)}
            </Dialog.Title>
            <Dialog.Description className="text-[12.5px] leading-relaxed text-(--ice-2)">
              تغییر حق بیمه/کارمزد/عوارض همراه با بازمحاسبهٔ اقساط باز و پورسانت ثبت می‌شود.
              ابتدا پیش‌نمایش را ببینید؛ اعداد ذخیره دقیقاً همان چیزی است که تأیید می‌کنید.
            </Dialog.Description>

            {inactive && (
              <div className="mt-3 rounded-(--r) border border-(--ember)/40 bg-(--ember)/10 px-3 py-2 text-[12px] text-(--ember)">
                الحاقیه فقط برای بیمه‌نامهٔ فعال قابل ثبت است.
              </div>
            )}

            <div className="mt-4 grid gap-3 sm:grid-cols-2">
              <label className="block">
                <span className="mb-1.5 block text-[11.5px] text-(--ice-3)">نوع الحاقیه</span>
                <select
                  value={type}
                  onChange={(e) => {
                    setType(e.target.value);
                    invalidate();
                  }}
                  className="w-full rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[13px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
                >
                  {Object.entries(ENDORSEMENT_TYPE_LABELS).map(([code, label]) => (
                    <option key={code} value={code}>
                      {label}
                    </option>
                  ))}
                </select>
              </label>

              <label className="block">
                <span className="mb-1.5 block text-[11.5px] text-(--ice-3)">تاریخ صدور *</span>
                <JalaliDateField
                  value={issueDate}
                  onChange={(iso) => {
                    setIssueDate(iso);
                    invalidate();
                  }}
                />
              </label>

              <label className="block">
                <span className="mb-1.5 block text-[11.5px] text-(--ice-3)">
                  شمارهٔ الحاقیه <span className="text-(--ice-3)">(اختیاری — خالی یعنی خودکار)</span>
                </span>
                <input
                  value={endorsementNo}
                  onChange={(e) => {
                    setEndorsementNo(e.target.value);
                    invalidate();
                  }}
                  placeholder={`${policyNumber}/01`}
                  maxLength={40}
                  className="w-full rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[13px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
                />
              </label>

              <label className="block sm:col-span-1">
                <span className="mb-1.5 block text-[11.5px] text-(--ice-3)">توضیح / علت (الزامی)</span>
                <input
                  value={description}
                  onChange={(e) => {
                    setDescription(e.target.value);
                    invalidate();
                  }}
                  maxLength={500}
                  placeholder="مثلاً: افزایش پوشش بدنه به درخواست مشتری"
                  className="w-full rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[13px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
                />
              </label>
            </div>

            {isCancel && (
              <div className="mt-3 grid gap-3 sm:grid-cols-2">
                <label className="block">
                  <span className="mb-1.5 block text-[11.5px] text-(--ice-3)">مبلغ برگشتی به مشتری (تومان) — مبلغ تأییدشدهٔ شرکت بیمه</span>
                  <MoneyInput
                    value={refundAmount}
                    onChange={(v) => {
                      setRefundAmount(v);
                      invalidate();
                    }}
                    placeholder="۰"
                  />
                </label>
                <label className="block">
                  <span className="mb-1.5 block text-[11.5px] text-(--ice-3)">تاریخ پرداخت برگشتی *</span>
                  <JalaliDateField
                    value={refundPaidOn}
                    onChange={(iso) => {
                      setRefundPaidOn(iso);
                      invalidate();
                    }}
                  />
                </label>
                <label className="block">
                  <span className="mb-1.5 block text-[11.5px] text-(--ice-3)">روش برگشت پول (پرداخت خروجی واقعی)</span>
                  <select
                    value={refundMethodType}
                    onChange={(e) => {
                      setRefundMethodType(e.target.value as "Cash" | "BankTransfer");
                      invalidate();
                    }}
                    className="w-full rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[13px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
                  >
                    <option value="Cash">نقدی از صندوق</option>
                    <option value="BankTransfer">واریز بانکی از حساب</option>
                  </select>
                </label>
                {refundMethodType === "Cash" ? (
                  <label className="block">
                    <span className="mb-1.5 block text-[11.5px] text-(--ice-3)">صندوق پرداخت برگشتی *</span>
                    <select
                      value={refundCashBoxId}
                      onChange={(e) => {
                        setRefundCashBoxId(e.target.value);
                        invalidate();
                      }}
                      className="w-full rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[13px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
                    >
                      <option value="">انتخاب کنید…</option>
                      {cashBoxes.filter((b) => b.isActive).map((b) => (
                        <option key={b.id} value={b.id}>{b.name}</option>
                      ))}
                    </select>
                  </label>
                ) : (
                  <label className="block">
                    <span className="mb-1.5 block text-[11.5px] text-(--ice-3)">حساب بانکی پرداخت برگشتی *</span>
                    <select
                      value={refundBankAccountId}
                      onChange={(e) => {
                        setRefundBankAccountId(e.target.value);
                        invalidate();
                      }}
                      className="w-full rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[13px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
                    >
                      <option value="">انتخاب کنید…</option>
                      {bankAccounts.filter((a) => a.isActive).map((a) => (
                        <option key={a.id} value={a.id}>{a.bankName} — {a.accountNumber}</option>
                      ))}
                    </select>
                  </label>
                )}
                <label className="block">
                  <span className="mb-1.5 block text-[11.5px] text-(--ice-3)">شمارهٔ مرجع برگشت (اختیاری)</span>
                  <input
                    value={refundReferenceNo}
                    onChange={(e) => {
                      setRefundReferenceNo(e.target.value);
                      invalidate();
                    }}
                    maxLength={120}
                    placeholder="رسید / حواله"
                    className="w-full rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[13px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
                  />
                </label>
              </div>
            )}

            {isCancel && (
              <p className="mt-3 rounded-(--r) border border-(--ember)/40 bg-(--ember)/10 px-3 py-2 text-[12px] text-(--ember)">
                ابطال بیمه‌نامهٔ پرداخت‌شده: مبلغ بیمه‌نامه دست نمی‌خورد؛ اقساط باز در مبلغ پرداخت‌شده بسته می‌شوند؛ پورسانت پرداخت‌نشده لغو می‌شود؛ برگشت پول با مبلغ و تاریخ بالا جدا ثبت می‌شود.
              </p>
            )}

            {!isInformation && !isCancel && (
              <div className="mt-3 grid gap-3 sm:grid-cols-3">
                <label className={`block ${PREMIUM_TYPES.has(type) ? "" : "opacity-45"}`}>
                  <span className="mb-1.5 block text-[11.5px] text-(--ice-3)">
                    تغییر حق بیمه (تومان)
                  </span>
                  <MoneyInput
                    value={PREMIUM_TYPES.has(type) ? premium : ""}
                    onChange={(v) => {
                      setPremium(v);
                      invalidate();
                    }}
                    placeholder="۰"
                  />
                </label>
                <label className={`block ${FEE_TYPES.has(type) ? "" : "opacity-45"}`}>
                  <span className="mb-1.5 block text-[11.5px] text-(--ice-3)">
                    تغییر کارمزد (تومان)
                  </span>
                  <MoneyInput
                    value={FEE_TYPES.has(type) ? serviceFee : ""}
                    onChange={(v) => {
                      setServiceFee(v);
                      invalidate();
                    }}
                    placeholder="۰"
                  />
                </label>
                <label className="block">
                  <span className="mb-1.5 block text-[11.5px] text-(--ice-3)">
                    تغییر عوارض (تومان)
                  </span>
                  <div className="flex gap-1.5">
                    <MoneyInput
                      value={levies}
                      onChange={(v) => {
                        setLevies(v);
                        invalidate();
                      }}
                      placeholder="۰"
                    />
                    <select
                      value={leviesSign}
                      onChange={(e) => {
                        setLeviesSign(Number(e.target.value) as 1 | -1);
                        invalidate();
                      }}
                      className="w-[62px] shrink-0 rounded-(--r) border border-(--edge-2) bg-(--fld) px-2 text-[12.5px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
                      aria-label="جهت تغییر عوارض"
                    >
                      <option value={1}>+</option>
                      <option value={-1}>−</option>
                    </select>
                  </div>
                </label>
              </div>
            )}

            {isInformation && (
              <p className="mt-3 rounded-(--r) border border-(--edge-2) bg-(--pane) px-3 py-2 text-[12px] text-(--ice-2)">
                اصلاح اطلاعات مبلغ یا اقساط را تغییر نمی‌دهد و فقط در تاریخچهٔ پرونده ثبت می‌شود.
              </p>
            )}

            {affectsInstallments && !isCancel && (
              <p className="mt-3 text-[11.5px] text-(--amber)">
                {hasOpenInstallments
                  ? "اقساط تسویه‌نشده به‌صورت مساوی (با حفظ کف پرداخت‌شده) بازتوزیع و پورسانت بازمحاسبه می‌شود."
                  : "همهٔ اقساط تسویه شده‌اند؛ ثبت تغییر مبلغ برای این بیمه‌نامه مجاز نیست."}
              </p>
            )}

            {installmentBlocked && (
              <p className="mt-2 text-[11.5px] text-(--ember)">
                برای بیمه‌نامهٔ اقساطی، تغییر مبلغ بدون قسط باز قابل اعمال نیست.
              </p>
            )}

            <ErrorBanner message={error} className="mt-3 text-[12px]" />

            {preview && (
              <div className="mt-4 rounded-(--r-lg) border border-(--edge) bg-(--pane) p-3.5">
                <div className="mb-2 flex items-center justify-between">
                  <span className="text-[12.5px] font-bold text-(--ice)">پیش‌نمایش {preview.endorsementNo}</span>
                  <span className="text-[11.5px] text-(--ice-3)">{toJalaliDisplay(preview.issueDate)}</span>
                </div>

                {isCancel && (
                  <div className="mb-3 rounded-(--r) border border-(--ember)/40 bg-(--ember)/10 px-3 py-2 text-[12px] text-(--ember) tabular-nums">
                    <span>مبلغ وصول‌شده از مشتری: {money(preview.collected)} تومان</span>
                    <span className="mx-2">|</span>
                    <span>
                      مبلغ برگشتی (پرداخت خروجی):{" "}
                      {preview.refundAmount === 0 ? (
                        <span className="text-(--ice-2)">۰ تومان — بدون خروجی نقدی</span>
                      ) : (
                        <span className="text-(--ember)">−{money(preview.refundAmount)} تومان</span>
                      )}
                    </span>
                    <span className="mx-2">|</span>
                    <span>تاریخ پرداخت برگشتی: {toJalaliDisplay(refundPaidOn)}</span>
                    <span className="mt-1 block text-(--ice-2)">
                      بدهی مشتری پس از ابطال: {money(preview.receivableDebt)} تومان
                    </span>
                    <span className="mt-1 block text-(--ice-2)">
                      پیشنهاد سیستم: {money(preview.suggestedRefund)} تومان از {fa(preview.elapsedMonths)} ماه سپری‌شده از {fa(preview.totalMonths)} ماه پوشش (سهم مدت سپری‌شده {money(preview.elapsedPremium)} تومان). مبلغ نهایی را می‌توانید اصلاح کنید.
                      {refundMagnitude !== preview.suggestedRefund && (
                        <button
                          type="button"
                          onClick={() => { setRefundAmount(String(preview.suggestedRefund)); invalidate(); }}
                          className="ms-2 rounded-(--r) border border-(--edge-2) px-2 py-0.5 text-[11px] font-semibold text-(--ice) hover:bg-(--hov)"
                        >
                          اعمال پیشنهاد سیستم
                        </button>
                      )}
                    </span>
                  </div>
                )}

                <div className="grid gap-2 sm:grid-cols-2">
                  {[
                    ["حق بیمهٔ خالص", preview.before.netPremium, preview.after.netPremium],
                    ["کارمزد خدمات", preview.before.serviceFee, preview.after.serviceFee],
                    ["عوارض قانونی", preview.before.levies, preview.after.levies],
                    ["مالیات بر ارزش افزوده", preview.before.vatAmount, preview.after.vatAmount],
                    ["جمع قابل دریافت", preview.before.totalReceivable, preview.after.totalReceivable],
                  ].map(([label, before, after]) => (
                    <div
                      key={label as string}
                      className="flex items-center justify-between rounded-(--r) border border-(--edge) px-3 py-2 text-[12.5px]"
                    >
                      <span className="text-(--ice-3)">{label}</span>
                      <span className="tabular-nums text-(--ice-2)">
                        {money(before as number)} → <b className="text-(--ice)">{money(after as number)}</b>
                      </span>
                    </div>
                  ))}
                </div>

                {preview.installments.length > 0 && (
                  <div className="mt-3 overflow-hidden rounded-(--r) border border-(--edge)">
                    <table className="w-full text-[12px]">
                      <thead className="bg-(--hov) text-(--ice-3)">
                        <tr>
                          {["قسط", "مبلغ قبل", "مبلغ بعد", "پرداخت‌شده", "وضعیت"].map((h) => (
                            <th key={h} className="px-2.5 py-1.5 text-start font-semibold">
                              {h}
                            </th>
                          ))}
                        </tr>
                      </thead>
                      <tbody>
                        {preview.installments.map((i) => (
                          <tr key={i.id} className="border-t border-(--edge)">
                            <td className="px-2.5 py-1.5 text-(--ice-2)">{fa(i.seqNo)}</td>
                            <td className="px-2.5 py-1.5 tabular-nums text-(--ice-3)">{money(i.amountBefore)}</td>
                            <td className="px-2.5 py-1.5 tabular-nums font-semibold text-(--ice)">
                              {money(i.amountAfter)}
                            </td>
                            <td className="px-2.5 py-1.5 tabular-nums text-(--ice-2)">{money(i.paidAmount)}</td>
                            <td className="px-2.5 py-1.5 text-(--ice-2)">
                              {INSTALLMENT_STATUS_LABEL[i.statusAfter] ?? i.statusAfter}
                            </td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                )}

                <div className="mt-3 grid gap-2 sm:grid-cols-2">
                  <div className="flex items-center justify-between rounded-(--r) border border-(--edge) px-3 py-2 text-[12.5px]">
                    <span className="text-(--ice-3)">پورسانت بازاریاب</span>
                    <span className="tabular-nums text-(--ice-2)">
                      {money(preview.commissionBefore.marketerTotal)} →{" "}
                      <b className="text-(--ice)">{money(preview.commissionAfter.marketerTotal)}</b>
                    </span>
                  </div>
                  <div className="flex items-center justify-between rounded-(--r) border border-(--edge) px-3 py-2 text-[12.5px]">
                    <span className="text-(--ice-3)">پورسانت نمایندگی</span>
                    <span className="tabular-nums text-(--ice-2)">
                      {money(preview.commissionBefore.agencyTotal)} →{" "}
                      <b className="text-(--ice)">{money(preview.commissionAfter.agencyTotal)}</b>
                    </span>
                  </div>
                  <div className="flex items-center justify-between rounded-(--r) border border-(--edge) px-3 py-2 text-[12.5px] sm:col-span-2">
                    <span className="text-(--ice-3)">
                      آزادشده از پورسانت نمایندگی (قابل پرداخت)
                    </span>
                    <span className="tabular-nums text-(--ice-2)">
                      {money(preview.commissionBefore.agencyReleasedTotal)} →{" "}
                      <b className="text-(--ice)">{money(preview.commissionAfter.agencyReleasedTotal)}</b>
                    </span>
                  </div>
                </div>

                {preview.warnings.map((w) => (
                  <p key={w} className="mt-2 text-[11.5px] text-(--amber)">
                    {w}
                  </p>
                ))}
              </div>
            )}

            <KeyboardHint
              items={[
                "Enter = فیلد بعدی",
                "Shift+Enter = فیلد قبلی",
                "نوع الحاقیه را با کلیدهای جهت‌دار انتخاب کنید",
              ]}
            />

            <div className="mt-4 flex flex-wrap justify-end gap-2">
              <button
                type="button"
                onClick={onClose}
                disabled={saving}
                className="rounded-(--r) border border-(--edge-2) px-4 py-2 text-[12.5px] font-semibold text-(--ice-2) disabled:opacity-50"
              >
                انصراف
              </button>
              <button
                type="button"
                onClick={() => void runPreview()}
                disabled={!formValid || previewing || saving || inactive || installmentBlocked}
                className="rounded-(--r) border border-(--edge-2) bg-(--pane) px-4 py-2 text-[12.5px] font-semibold text-(--ice) transition-colors hover:bg-(--hov) disabled:cursor-not-allowed disabled:opacity-50"
              >
                {previewing ? "در حال محاسبه…" : "پیش‌نمایش"}
              </button>
              <button
                type="button"
                onClick={() => void save()}
                disabled={!preview || saving || previewing || inactive}
                className="rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105 disabled:cursor-not-allowed disabled:opacity-50"
              >
                {saving ? "در حال ثبت…" : isCancel ? "ثبت ابطال" : "ثبت الحاقیه"}
              </button>
            </div>
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}
