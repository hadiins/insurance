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
import { focusFirstField } from "../../lib/enterNavigation";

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

/** The settle endpoint accepts only these three — PosDirect routes money to the insurer's account,
 * which is not the agency's own receivable. Keeping the UI to the allowed set avoids a server
 * rejection the agent would have to decode. */
type SettleMethodType = "Cash" | "BankTransfer" | "Cheque";

export interface SettlementResultDto {
  paymentId: string;
  receivableId: string;
  amount: number;
  paidAmount: number;
  remaining: number;
  status: string;
}

export function CustomerReceivableSettlementDialog({
  receivableId,
  policyNumber,
  remaining,
  onClose,
  onSettled,
}: {
  receivableId: string;
  policyNumber: string;
  remaining: number;
  onClose: () => void;
  /** Called after a successful receipt with the fresh state of the claim (paid/remaining/status). */
  onSettled: (result: SettlementResultDto) => void;
}) {
  const uid = useId();
  const [amount, setAmount] = useState(String(Math.round(remaining)));
  const [paidOn, setPaidOn] = useState(todayIsoLocal());
  const [methodType, setMethodType] = useState<SettleMethodType>("Cash");
  const [cashBoxId, setCashBoxId] = useState("");
  const [bankAccountId, setBankAccountId] = useState("");
  const [cashBoxes, setCashBoxes] = useState<CashBoxDto[]>([]);
  const [bankAccounts, setBankAccounts] = useState<BankAccountDto[]>([]);
  const [banks, setBanks] = useState<BankDto[]>([]);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [result, setResult] = useState<SettlementResultDto | null>(null);
  // Stability across a retry is the whole point: a failed/timed-out submit must reuse the same
  // key, while a later receipt on the same claim gets a new one.
  const clientRequestId = useRef(createRequestId());

  const [referenceNo, setReferenceNo] = useState("");
  const [note, setNote] = useState("");
  const [chequeNumber, setChequeNumber] = useState("");
  const [chequeBankName, setChequeBankName] = useState("");
  const [chequeDueDate, setChequeDueDate] = useState(todayIsoLocal());
  const [chequePresenterName, setChequePresenterName] = useState("");

  useEffect(() => {
    clientRequestId.current = createRequestId();
  }, [receivableId]);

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

  const methodLabel: Record<SettleMethodType, string> = {
    Cash: "نقدی",
    BankTransfer: "واریز بانکی",
    Cheque: "چک",
  };

  async function submit() {
    const numericAmount = Number(amount);
    if (!Number.isFinite(numericAmount) || numericAmount <= 0) {
      setError("مبلغ دریافت باید مثبت باشد.");
      return;
    }
    if (numericAmount > remaining) {
      setError("مبلغ دریافت از ماندهٔ مطالبه بیشتر است.");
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
      const settled = await api.post<SettlementResultDto>(`/receivables/${receivableId}/settle`, {
        amount: numericAmount,
        paidOn,
        method: methodLabel[methodType],
        referenceNo: referenceNo.trim() || null,
        methodType,
        cashBoxId: methodType === "Cash" || methodType === "Cheque" ? cashBoxId : null,
        bankAccountId: methodType === "BankTransfer" ? bankAccountId : null,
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
        // Describes the receipt or the action taken on it, never the person paying (rule 8).
        note: note.trim() || null,
        clientRequestId: clientRequestId.current,
      });
      clientRequestId.current = createRequestId();
      setResult(settled);
      onSettled(settled);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "ثبت دریافت مطالبه ناموفق بود.");
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <Dialog.Root open onOpenChange={(open) => !open && onClose()}>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-[60] bg-black/55" />
        <Dialog.Content
          className="fixed inset-0 z-[60] overflow-y-auto"
          onOpenAutoFocus={(event) => {
            if (focusFirstField(event.currentTarget as HTMLElement)) event.preventDefault();
          }}
        >
          <div className="grid min-h-full place-items-center p-5">
            <div className="w-full max-w-[380px] rounded-(--r-lg) border border-(--edge-2) bg-(--slate) p-5.5 shadow-[var(--sh)]">
            <Dialog.Title className="mb-1.5 text-[15px] font-bold text-(--ice)">دریافت تسویهٔ مطالبه</Dialog.Title>
            <Dialog.Description className="mb-4.5 text-[13.5px] text-(--ice-2)">
              بیمه‌نامهٔ {fa(policyNumber)} — ماندهٔ {money(remaining)} تومان
            </Dialog.Description>

            {result ? (
              <div>
                <div className="mb-4 space-y-2">
                  <div className="flex items-center justify-between rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[12.5px]">
                    <span className="text-(--ice-2)">دریافت شد</span>
                    <span className="font-bold text-(--ice)">{money(result.amount)}</span>
                  </div>
                  <div className="flex items-center justify-between rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[12.5px]">
                    <span className="text-(--ice-2)">ماندهٔ باقی‌مانده</span>
                    <span className="font-bold text-(--ice)">{money(result.remaining)}</span>
                  </div>
                  {result.status === "Settled" && (
                    <div className="rounded-(--r) border border-(--mint)/30 bg-(--mint)/10 px-3 py-2 text-[12.5px] text-(--mint)">
                      مطالبه به‌طور کامل تسویه شد.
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
            ) : (
              <div>
                <ErrorBanner message={error} className="mb-3 text-[12.5px]" />

                <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">مبلغ دریافت (تومان)<RequiredMark /></label>
                <MoneyInput value={amount} onChange={setAmount} className={`mb-3.5 ${INPUT_CLASS} tabular-nums`} />

                <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">تاریخ دریافت</label>
                <div className="mb-3.5">
                  <JalaliDateField value={paidOn} onChange={setPaidOn} className={`${INPUT_CLASS} tabular-nums`} />
                </div>

                <label htmlFor={`${uid}-method`} className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">روش پرداخت</label>
                <select
                  id={`${uid}-method`} value={methodType}
                  onChange={(e) => setMethodType(e.target.value as SettleMethodType)}
                  className={`mb-3.5 ${INPUT_CLASS}`}
                >
                  <option value="Cash">نقدی</option>
                  <option value="BankTransfer">واریز بانکی</option>
                  <option value="Cheque">چک</option>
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

                <label htmlFor={`${uid}-reference`} className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">شمارهٔ مرجع (اختیاری)</label>
                <input
                  id={`${uid}-reference`} value={referenceNo}
                  onChange={(e) => setReferenceNo(e.target.value)}
                  dir="ltr"
                  className={`mb-3.5 ${INPUT_CLASS}`}
                />

                <label htmlFor={`${uid}-note`} className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">
                  یادداشت پرداخت (اختیاری)
                </label>
                <input
                  id={`${uid}-note`} value={note}
                  onChange={(e) => setNote(e.target.value)}
                  maxLength={300}
                  placeholder="مثلاً: دریافت نقدی از مشتری بابت ابطال"
                  className={`mb-3.5 ${INPUT_CLASS}`}
                />

                <KeyboardHint items={["Enter = فیلد بعدی", "Shift+Enter = فیلد قبلی"]} />

                <div className="mt-3 flex gap-2">
                  <button type="button" onClick={submit} disabled={submitting} className={BTN_PRIMARY}>
                    {submitting ? "در حال ثبت…" : "ثبت دریافت"}
                  </button>
                  <button type="button" onClick={onClose} className={BTN_SECONDARY}>
                    انصراف
                  </button>
                </div>
              </div>
            )}
          </div>
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}
