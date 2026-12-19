import * as Dialog from "@radix-ui/react-dialog";
import { useEffect, useId, useRef, useState } from "react";
import { api, ApiError, createRequestId, errorMessage } from "../../lib/api";
import { fa, money } from "../../lib/persian";
import { todayIsoLocal } from "../../lib/jalali";
import { MoneyInput } from "../../components/MoneyInput";
import { JalaliDateField } from "../../components/JalaliDateField";
import { BTN_PRIMARY, BTN_SECONDARY, INPUT_CLASS, RequiredMark } from "../../components/form";
import { ErrorBanner } from "../../components/ErrorState";
import { KeyboardHint } from "../../components/KeyboardHint";
import { focusFirstField, useEnterNavigation } from "../../lib/enterNavigation";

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

interface BankDto {
  id: string;
  name: string;
  isActive: boolean;
}

type MethodType = "Cash" | "BankTransfer" | "Cheque" | "PosDirect";

interface AllocationLineDto {
  installmentId: string;
  seqNo: number;
  policyNumber: string;
  amount: number;
}

interface PaymentResultDto {
  paymentId: string;
  amount: number;
  allocations: AllocationLineDto[];
  unallocatedAmount: number;
}

/** The id the Today dashboard scrolls to when a row's «دریافت» button is pressed. */
export const RECORD_PAYMENT_PANEL_ID = "record-payment-panel";

/** Explicit split of one payment across installments. The server's default allocation walks every
 * unsettled installment of the CUSTOMER (oldest first), so a policy-level settlement must pin the
 * exact installments it showed the operator. */
export interface PaymentAllocationInput {
  installmentId: string;
  amount: number;
}

export function RecordPaymentDialog({
  installmentId,
  customerFullName,
  suggestedAmount,
  allocations,
  onClose,
  onRecorded,
  variant = "modal",
}: {
  installmentId: string;
  customerFullName: string;
  suggestedAmount: number;
  /** When present the amount is locked to this exact split and sent as `allocations`. */
  allocations?: PaymentAllocationInput[];
  onClose: () => void;
  onRecorded: () => void;
  /** "modal" is the original behaviour and stays the default for the record pages that open this
   * over their content. "inline" renders the same form as a panel inside the page, which is what
   * the Today dashboard wants — the agent should not lose sight of the row they clicked. The
   * validation, the request and the result rendering are identical either way. */
  variant?: "modal" | "inline";
}) {
  if (variant === "inline") {
    return (
      <section
        id={RECORD_PAYMENT_PANEL_ID}
        className="rounded-(--r-lg) border border-(--edge) bg-(--pane) p-3.5"
      >
        <div className="mb-1 text-[13.5px] font-bold text-(--ice)">ثبت دریافت</div>
        <div className="mb-3.5 text-[12.5px] text-(--ice-2)">{customerFullName}</div>
        <PaymentForm
          installmentId={installmentId}
          suggestedAmount={suggestedAmount}
          allocations={allocations}
          onClose={onClose}
          onRecorded={onRecorded}
        />
      </section>
    );
  }

  return (
    <Dialog.Root open onOpenChange={(open) => !open && onClose()}>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-[60] bg-black/55" />
        <Dialog.Content
          className="fixed inset-0 z-[60] overflow-y-auto"
          onOpenAutoFocus={(event) => {
            // اولین Enter باید در فیلد مبلغ کار کند، نه روی دکمهٔ بستن/انصراف.
            if (focusFirstField(event.currentTarget as HTMLElement)) event.preventDefault();
          }}
        >
          <div className="grid min-h-full place-items-center p-5">
            <div className="w-full max-w-[380px] rounded-(--r-lg) border border-(--edge-2) bg-(--slate) p-5.5 shadow-[var(--sh)]">
            <Dialog.Title className="mb-1.5 text-[15px] font-bold text-(--ice)">ثبت پرداخت</Dialog.Title>
            <Dialog.Description className="mb-4.5 text-[13.5px] text-(--ice-2)">{customerFullName}</Dialog.Description>
            <PaymentForm
              installmentId={installmentId}
              suggestedAmount={suggestedAmount}
              allocations={allocations}
              onClose={onClose}
              onRecorded={onRecorded}
            />
          </div>
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}

/** The form itself, with no chrome of its own, so the modal and the inline panel can never drift
 * apart in what they validate or send. */
function PaymentForm({
  installmentId,
  suggestedAmount,
  allocations,
  onClose,
  onRecorded,
}: {
  installmentId: string;
  suggestedAmount: number;
  allocations?: PaymentAllocationInput[];
  onClose: () => void;
  onRecorded: () => void;
}) {
  const lockedAllocations = allocations && allocations.length > 0 ? allocations : null;
  const uid = useId();
  const [amount, setAmount] = useState(String(Math.round(suggestedAmount)));
  const [paidOn, setPaidOn] = useState(todayIsoLocal());
  const [methodType, setMethodType] = useState<MethodType>("Cash");
  const [cashBoxId, setCashBoxId] = useState("");
  const [bankAccountId, setBankAccountId] = useState("");
  const [cashBoxes, setCashBoxes] = useState<CashBoxDto[]>([]);
  const [bankAccounts, setBankAccounts] = useState<BankAccountDto[]>([]);
  const [banks, setBanks] = useState<BankDto[]>([]);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [result, setResult] = useState<PaymentResultDto | null>(null);
  // Stability across a retry is the whole point: a failed/timed-out submit must reuse the same
  // key, while the next payment gets a new one.
  const clientRequestId = useRef(createRequestId());
  const onKeyDown = useEnterNavigation();

  const [referenceNo, setReferenceNo] = useState("");
  const [note, setNote] = useState("");
  const [chequeNumber, setChequeNumber] = useState("");
  const [chequeBankName, setChequeBankName] = useState("");
  const [chequeDueDate, setChequeDueDate] = useState(todayIsoLocal());
  const [chequePresenterName, setChequePresenterName] = useState("");

  useEffect(() => {
    clientRequestId.current = createRequestId();
  }, [installmentId]);

  useEffect(() => {
    api
      .get<CashBoxDto[]>("/settings/cash-and-bank/cash-boxes")
      .then((list) => {
        setCashBoxes(list);
        const active = list.find((b) => b.isActive);
        if (active) setCashBoxId(active.id);
      })
      .catch((err) => setError(errorMessage(err, "بارگذاری فهرست صندوق‌ها ناموفق بود.")));
    api
      .get<BankAccountDto[]>("/settings/cash-and-bank/bank-accounts")
      .then(setBankAccounts)
      .catch((err) => setError(errorMessage(err, "بارگذاری فهرست حساب‌های بانکی ناموفق بود.")));
    api
      .get<BankDto[]>("/settings/cash-and-bank/banks")
      .then(setBanks)
      .catch((err) => setError(errorMessage(err, "بارگذاری فهرست بانک‌ها ناموفق بود.")));
  }, []);

  const methodLabel: Record<MethodType, string> = {
    Cash: "نقدی",
    BankTransfer: "واریز بانکی",
    Cheque: "چک",
    PosDirect: "پوز مستقیم بیمه‌گر",
  };

  async function submit() {
    // The locked split is the source of truth for the amount, so what the UI shows and what the
    // server allocates can never diverge.
    const numericAmount = lockedAllocations
      ? lockedAllocations.reduce((sum, a) => sum + a.amount, 0)
      : Number(amount);
    if (!Number.isFinite(numericAmount) || numericAmount <= 0) {
      setError("مبلغ پرداخت باید مثبت باشد.");
      return;
    }
    if ((methodType === "Cash" || methodType === "Cheque") && !cashBoxId) {
      setError("انتخاب صندوق الزامی است.");
      return;
    }
    if (methodType === "BankTransfer" && !bankAccountId) {
      setError("انتخاب حساب بانکی الزامی است.");
      return;
    }
    if (methodType === "Cheque" && (!chequeNumber.trim() || !chequeBankName.trim() || !chequePresenterName.trim())) {
      setError("شمارهٔ چک، بانک عامل و نام تحویل‌دهنده الزامی است.");
      return;
    }

    setSubmitting(true);
    setError(null);
    try {
      const recorded = await api.post<PaymentResultDto>("/payments", {
        installmentIdHint: installmentId,
        amount: numericAmount,
        paidOn,
        method: methodLabel[methodType],
        referenceNo: referenceNo.trim() || null,
        methodType,
        cashBoxId: methodType === "Cash" || methodType === "Cheque" ? cashBoxId : null,
        bankAccountId: methodType === "BankTransfer" ? bankAccountId : null,
        allocations: lockedAllocations ?? undefined,
        cheque:
          methodType === "Cheque"
            ? {
                chequeNumber: chequeNumber.trim(),
                bankName: chequeBankName.trim(),
                dueDate: chequeDueDate,
                presenterName: chequePresenterName.trim(),
                cashBoxId,
              }
            : null,
        // Describes the payment or the action taken on it, never the person paying (rule 8).
        note: note.trim() || null,
        clientRequestId: clientRequestId.current,
      });
      clientRequestId.current = createRequestId();
      setResult(recorded);
      onRecorded();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "ثبت پرداخت ناموفق بود.");
    } finally {
      setSubmitting(false);
    }
  }

  if (result) {
    return (
      <div onKeyDown={onKeyDown}>
        <div className="mb-4 space-y-2">
          {result.allocations.map((line) => (
            <div
              key={line.installmentId}
              className="flex items-center justify-between rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[12.5px]"
            >
              <span className="text-(--ice-2)">قسط شمارهٔ {fa(line.seqNo)}</span>
              <span className="font-bold text-(--ice)">{money(line.amount)}</span>
            </div>
          ))}
          {result.unallocatedAmount > 0 && (
            <div className="rounded-(--r) border border-(--amber)/30 bg-(--amber)/10 px-3 py-2 text-[12.5px] text-(--amber)">
              {money(result.unallocatedAmount)} تومان مازاد — به‌عنوان اعتبار مشتری باقی ماند.
            </div>
          )}
        </div>
        <button
          type="button"
          onClick={onClose}
          className="w-full rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) shadow-[var(--gl-mint)] transition-colors hover:brightness-105"
        >
          بستن
        </button>
      </div>
    );
  }

  return (
    <div onKeyDown={onKeyDown}>
      <ErrorBanner message={error} className="mb-3 text-[12.5px]" />

      <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">مبلغ (تومان)<RequiredMark /></label>
      {lockedAllocations ? (
        <>
          <div className={`mb-1.5 ${INPUT_CLASS} tabular-nums bg-(--slate) text-(--ice-3)`}>
            {money(lockedAllocations.reduce((sum, a) => sum + a.amount, 0))}
          </div>
          <div className="mb-3.5 text-[11px] text-(--ice-3)">
            تخصیص قفل است: مبلغ دقیقاً به همین {fa(lockedAllocations.length)} قسط اختصاص می‌یابد و به
            بیمه‌نامهٔ دیگری سرایت نمی‌کند.
          </div>
        </>
      ) : (
        <MoneyInput value={amount} onChange={setAmount} className={`mb-3.5 ${INPUT_CLASS} tabular-nums`} />
      )}

      <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">تاریخ دریافت</label>
      <div className="mb-3.5">
        <JalaliDateField value={paidOn} onChange={setPaidOn} className={`${INPUT_CLASS} tabular-nums`} />
      </div>

      <label htmlFor={`${uid}-method`} className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">روش پرداخت</label>
      <select
        id={`${uid}-method`} value={methodType}
        onChange={(e) => setMethodType(e.target.value as MethodType)}
        className={`mb-3.5 ${INPUT_CLASS}`}
      >
        <option value="Cash">نقدی</option>
        <option value="BankTransfer">واریز بانکی</option>
        <option value="Cheque">چک</option>
        <option value="PosDirect">پوز مستقیم بیمه‌گر</option>
      </select>

      {methodType === "BankTransfer" && (
        <>
          <label htmlFor={`${uid}-bank-account`} className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">حساب بانکی<RequiredMark /></label>
          <select
            id={`${uid}-bank-account`} value={bankAccountId}
            onChange={(e) => setBankAccountId(e.target.value)}
            className={`mb-4.5 ${INPUT_CLASS}`}
          >
            <option value="">انتخاب کنید…</option>
            {bankAccounts.filter((a) => a.isActive).map((a) => (
              <option key={a.id} value={a.id}>
                {a.bankName} — {a.accountNumber}
              </option>
            ))}
          </select>
        </>
      )}

      {(methodType === "Cash" || methodType === "Cheque") && (
        <>
          <label htmlFor={`${uid}-cash-box`} className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">
            صندوق {methodType === "Cheque" && "(محل نگهداری چک)"}
            <RequiredMark />
          </label>
          <select
            id={`${uid}-cash-box`} value={cashBoxId}
            onChange={(e) => setCashBoxId(e.target.value)}
            className={`mb-4.5 ${INPUT_CLASS}`}
          >
            <option value="">انتخاب کنید…</option>
            {cashBoxes.filter((b) => b.isActive).map((b) => (
              <option key={b.id} value={b.id}>
                {b.name}
              </option>
            ))}
          </select>
        </>
      )}

      {methodType === "PosDirect" && (
        <>
          <div className="mb-3 rounded-(--r) border border-(--edge-2) bg-(--fld)/50 px-3 py-2 text-[12.5px] text-(--ice-3)">
            مبلغ مستقیماً به حساب بیمه‌گر واریز می‌شود — نیازی به انتخاب صندوق یا حساب بانکی نیست.
          </div>
          <label htmlFor={`${uid}-reference`} className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">شمارهٔ مرجع/ترمینال (اختیاری)</label>
          <input
            id={`${uid}-reference`} value={referenceNo}
            onChange={(e) => setReferenceNo(e.target.value)}
            dir="ltr"
            className={`mb-4.5 ${INPUT_CLASS}`}
          />
        </>
      )}

      {methodType === "Cheque" && (
        <div className="mb-4.5 grid grid-cols-2 gap-2 rounded-(--r) border border-(--edge-2) bg-(--fld)/50 p-2.5">
          <div>
            <label htmlFor={`${uid}-cheque-number`} className="mb-1 block text-[11.5px] tracking-wider text-(--ice-3)">شمارهٔ چک<RequiredMark /></label>
            <input id={`${uid}-cheque-number`} value={chequeNumber} onChange={(e) => setChequeNumber(e.target.value)} dir="ltr" className={INPUT_CLASS} />
          </div>
          <div>
            <label htmlFor={`${uid}-cheque-bank`} className="mb-1 block text-[11.5px] tracking-wider text-(--ice-3)">بانک عامل<RequiredMark /></label>
            <select id={`${uid}-cheque-bank`} value={chequeBankName} onChange={(e) => setChequeBankName(e.target.value)} className={INPUT_CLASS}>
              <option value="">انتخاب کنید…</option>
              {banks.filter((b) => b.isActive).map((b) => (
                <option key={b.id} value={b.name}>
                  {b.name}
                </option>
              ))}
            </select>
          </div>
          <div>
            <label className="mb-1 block text-[11.5px] tracking-wider text-(--ice-3)">تاریخ سررسید</label>
            <JalaliDateField value={chequeDueDate} onChange={setChequeDueDate} />
          </div>
          <div>
            <label htmlFor={`${uid}-cheque-presenter`} className="mb-1 block text-[11.5px] tracking-wider text-(--ice-3)">تحویل‌دهنده<RequiredMark /></label>
            <input id={`${uid}-cheque-presenter`} value={chequePresenterName} onChange={(e) => setChequePresenterName(e.target.value)} className={INPUT_CLASS} />
          </div>
        </div>
      )}

      {/* Free text about the payment, not about the payer — CLAUDE.md rule 8 is why the label says
          which one this is. Number stays free-form: the mockup's 12-digit rule is deliberately not
          enforced (owner decision), and ReferenceNo is a receipt reference an agent may not have. */}
      <label htmlFor={`${uid}-note`} className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">
        یادداشت پرداخت (اختیاری)
      </label>
      <input
        id={`${uid}-note`} value={note}
        onChange={(e) => setNote(e.target.value)}
        maxLength={300}
        placeholder="مثلاً: چک پست‌دیت برای تحویل در شعبه"
        className={`mb-3.5 ${INPUT_CLASS}`}
      />

      <KeyboardHint
        items={["Enter = فیلد بعدی", "Shift+Enter = فیلد قبلی", "روش پرداخت را با کلیدهای جهت‌دار انتخاب کنید"]}
      />

      <div className="mt-3 flex gap-2">
        <button type="button" onClick={submit} disabled={submitting} className={BTN_PRIMARY}>
          {submitting ? "در حال ثبت…" : "ثبت پرداخت"}
        </button>
        <button type="button" onClick={onClose} className={BTN_SECONDARY}>
          انصراف
        </button>
      </div>
    </div>
  );
}
