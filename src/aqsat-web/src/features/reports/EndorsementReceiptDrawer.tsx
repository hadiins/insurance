import { useEffect, useRef, useState } from "react";
import { api, ApiError, createRequestId, errorMessage } from "../../lib/api";
import { money } from "../../lib/persian";
import { todayIsoLocal } from "../../lib/jalali";
import { MoneyInput } from "../../components/MoneyInput";
import { JalaliDateField } from "../../components/JalaliDateField";
import { SlideOver } from "../../components/SlideOver";
import { BTN_PRIMARY, INPUT_CLASS, RequiredMark } from "../../components/form";
import { ErrorBanner } from "../../components/ErrorState";

type MethodType = "Cash" | "BankTransfer" | "PosDirect";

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

export interface EndorsementReceiptTarget {
  policyId: string;
  policyNumber: string;
  customerFullName: string;
  outstanding: number;
  endorsements: { id: string; endorsementNo: string; remaining: number }[];
}

interface ReceiptResult {
  paymentId: string;
  amount: number;
  policyRemaining: number;
  endorsementRemaining: number | null;
  releasedCommission: number;
}

/** The server caps a receipt twice (policy balance AND document balance), so the form shows the
 * smaller of the two: receipts recorded before the endorsement link existed leave the document
 * owing more than the policy does, and only the policy figure is actually collectible. */
function receiptCap(outstanding: number, remaining?: number): number {
  const policy = Math.max(0, outstanding);
  return remaining === undefined ? policy : Math.min(Math.max(0, remaining), policy);
}

const METHOD_LABEL: Record<MethodType, string> = {
  Cash: "نقدی",
  BankTransfer: "واریز بانکی",
  PosDirect: "پوز مستقیم بیمه‌گر",
};

/**
 * فرم دریافت بابت الحاقیهٔ نقدی (AGENTS.md §1.4: Slide-over، نه مدال تمام‌صفحه).
 *
 * سقف مبلغ از همان عددی می‌آید که فهرست نشان می‌دهد و سرور هم آن را در تراکنش Serializable
 * دوباره بررسی می‌کند؛ پس این فرم فقط راهنمای اپراتور است، نه مرجع اعتبارسنجی.
 */
export function EndorsementReceiptDrawer({
  target,
  onClose,
  onRecorded,
}: {
  target: EndorsementReceiptTarget | null;
  onClose: () => void;
  onRecorded: () => void;
}) {
  const [endorsementId, setEndorsementId] = useState("");
  const [amount, setAmount] = useState("");
  const [paidOn, setPaidOn] = useState(todayIsoLocal());
  const [methodType, setMethodType] = useState<MethodType>("Cash");
  const [cashBoxId, setCashBoxId] = useState("");
  const [bankAccountId, setBankAccountId] = useState("");
  const [cashBoxes, setCashBoxes] = useState<CashBoxDto[]>([]);
  const [bankAccounts, setBankAccounts] = useState<BankAccountDto[]>([]);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [result, setResult] = useState<ReceiptResult | null>(null);
  const clientRequestId = useRef(createRequestId());

  const selected = target?.endorsements.find((e) => e.id === endorsementId);
  const cap = receiptCap(target?.outstanding ?? 0, selected?.remaining);

  // Every fresh opening starts from the document the operator clicked and its own remaining
  // balance — never the previous attempt's numbers.
  useEffect(() => {
    if (!target) return;
    const first = target.endorsements.find((e) => e.remaining > 0);
    setEndorsementId(first?.id ?? "");
    setAmount(String(Math.round(receiptCap(target.outstanding, first?.remaining))));
    setPaidOn(todayIsoLocal());
    setMethodType("Cash");
    setBankAccountId("");
    setError(null);
    setResult(null);
    clientRequestId.current = createRequestId();
  }, [target]);

  useEffect(() => {
    if (!target) return;
    api
      .get<CashBoxDto[]>("/settings/cash-and-bank/cash-boxes")
      .then((list) => {
        setCashBoxes(list);
        const active = list.filter((b) => b.isActive);
        if (active.length === 1) setCashBoxId(active[0].id);
      })
      .catch((err) => setError(errorMessage(err, "بارگذاری فهرست صندوق‌ها ناموفق بود.")));
    api
      .get<BankAccountDto[]>("/settings/cash-and-bank/bank-accounts")
      .then(setBankAccounts)
      .catch((err) => setError(errorMessage(err, "بارگذاری فهرست حساب‌های بانکی ناموفق بود.")));
  }, [target]);

  function pickEndorsement(id: string) {
    setEndorsementId(id);
    const line = target?.endorsements.find((e) => e.id === id);
    if (line) setAmount(String(Math.round(receiptCap(target?.outstanding ?? 0, line.remaining))));
  }

  async function submit() {
    if (!target) return;
    const numericAmount = Number(amount);
    if (!Number.isFinite(numericAmount) || numericAmount <= 0) {
      setError("مبلغ دریافت باید مثبت باشد.");
      return;
    }
    if (numericAmount > cap) {
      setError(`مبلغ از ماندهٔ ${money(cap)} تومان بیشتر است.`);
      return;
    }
    if (methodType === "Cash" && !cashBoxId) {
      setError("انتخاب صندوق الزامی است.");
      return;
    }
    if (methodType === "BankTransfer" && !bankAccountId) {
      setError("انتخاب حساب بانکی الزامی است.");
      return;
    }

    setSubmitting(true);
    setError(null);
    try {
      const response = await api.post<ReceiptResult>(`/policies/${target.policyId}/endorsement-receipts`, {
        amount: numericAmount,
        paidOn,
        method: METHOD_LABEL[methodType],
        methodType,
        endorsementId: endorsementId || null,
        cashBoxId: methodType === "Cash" ? cashBoxId : null,
        bankAccountId: methodType === "BankTransfer" ? bankAccountId : null,
        clientRequestId: clientRequestId.current,
      });
      setResult(response);
      onRecorded();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "خطا در ثبت دریافت");
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <SlideOver
      open={target !== null}
      onOpenChange={(open) => !open && onClose()}
      title="ثبت دریافت بابت الحاقیه"
      subtitle={target ? `${target.policyNumber} — ${target.customerFullName}` : undefined}
      footer={
        result ? (
          <button type="button" className={`${BTN_PRIMARY} w-full`} onClick={onClose}>
            بستن
          </button>
        ) : (
          <button type="button" className={`${BTN_PRIMARY} w-full`} disabled={submitting} onClick={submit}>
            {submitting ? "در حال ثبت…" : "ثبت دریافت"}
          </button>
        )
      }
    >
      {result ? (
        <div className="space-y-2 text-[12.5px] text-(--ice-2)">
          <div className="rounded-(--r) border border-(--edge) bg-(--hov) p-3">
            دریافت <span className="font-bold tabular-nums text-(--ice)">{money(result.amount)}</span> تومان ثبت شد.
          </div>
          <div className="flex justify-between border-b border-(--edge) pb-1.5">
            <span>ماندهٔ بیمه‌نامه</span>
            <span className="tabular-nums">{money(result.policyRemaining)}</span>
          </div>
          {result.endorsementRemaining !== null && (
            <div className="flex justify-between border-b border-(--edge) pb-1.5">
              <span>ماندهٔ الحاقیه</span>
              <span className="tabular-nums">{money(result.endorsementRemaining)}</span>
            </div>
          )}
          <div className="flex justify-between">
            <span>پورسانت آزادشده</span>
            <span className="tabular-nums text-(--mint)">{money(result.releasedCommission)}</span>
          </div>
        </div>
      ) : (
        <div>
          {error && <ErrorBanner message={error} className="mb-3 text-[12px]" />}

          {target && target.endorsements.length > 0 && (
            <>
              <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">الحاقیه</label>
              <select
                value={endorsementId}
                onChange={(e) => pickEndorsement(e.target.value)}
                className={`mb-3.5 ${INPUT_CLASS}`}
              >
                {target.endorsements.map((e) => (
                  <option key={e.id} value={e.id} disabled={e.remaining <= 0}>
                    {e.endorsementNo} — مانده {money(e.remaining)}
                  </option>
                ))}
              </select>
            </>
          )}

          <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">
            مبلغ دریافت (حداکثر {money(cap)})
          </label>
          <MoneyInput value={amount} onChange={setAmount} className={`mb-3.5 ${INPUT_CLASS} tabular-nums`} />

          <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">تاریخ دریافت</label>
          <div className="mb-3.5">
            <JalaliDateField value={paidOn} onChange={setPaidOn} className={`${INPUT_CLASS} tabular-nums`} />
          </div>

          <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">روش پرداخت</label>
          <select
            value={methodType}
            onChange={(e) => setMethodType(e.target.value as MethodType)}
            className={`mb-3.5 ${INPUT_CLASS}`}
          >
            <option value="Cash">نقدی</option>
            <option value="BankTransfer">واریز بانکی</option>
            <option value="PosDirect">پوز مستقیم بیمه‌گر</option>
          </select>

          {methodType === "Cash" && (
            <>
                             <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">صندوق<RequiredMark /></label>
              <select
                value={cashBoxId}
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

          {methodType === "BankTransfer" && (
            <>
                             <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">حساب بانکی<RequiredMark /></label>
              <select
                value={bankAccountId}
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
        </div>
      )}
    </SlideOver>
  );
}
