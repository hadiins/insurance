import { useCallback, useEffect, useMemo, useState } from "react";
import { useTabsStore } from "../../app/store/tabsStore";
import { useTabKey } from "../shell/TabContext";
import { useDraftState } from "../shell/useDraftState";
import { api, ApiError, errorMessage } from "../../lib/api";
import {
  classifyIdentityDoc,
  fa,
  isForeignResidentId,
  isValidNationalId,
  isValidPassport,
  money,
  normalizeVehicleManufactureYear,
  toLatinDigits,
  type CustomerKind,
} from "../../lib/persian";
import { PolicyNumberField, type PolicyNumberSuggestionDto } from "./PolicyNumberField";
import { IdentityKindPicker } from "../../components/IdentityKindPicker";
import { PlateField, EMPTY_PLATE, isPlateFilled, type PlateParts } from "./PlateField";
import { JalaliDateField } from "../../components/JalaliDateField";
import { CollapsibleSection } from "../../components/CollapsibleSection";
import { addDaysIsoLocal, addOneJalaliYear, toJalaliDateTimeDisplay, toJalaliDisplay, todayIsoLocal } from "../../lib/jalali";
import { MoneyInput } from "../../components/MoneyInput";
import { BTN_PRIMARY, BTN_SECONDARY, INPUT_CLASS, RequiredMark } from "../../components/form";
import { PolicyVerificationStep } from "./PolicyVerificationStep";
import { WarningIcon } from "@phosphor-icons/react";
import type { CreditReportDto } from "../../components/CreditReportCard";
import { useNetworkRiskLookup } from "../risk/riskApi";
import { NetworkRiskWizardSummary } from "../risk/NetworkRiskResultCard";
import { CustomerRiskWizardSummary } from "../risk/CustomerRiskWizardSummary";
import { ErrorBanner } from "../../components/ErrorState";

interface InsuranceLineDto {
  id: string;
  parentId: string | null;
  code: string;
  nameFa: string;
  requiresVehicle: boolean;
  requiresProperty: boolean;
  requiresOccupation: boolean;
  sortOrder: number;
}

interface OccupationOptionDto {
  id: string;
  title: string;
  classTier: number | null;
}

interface CreatePolicyResultDto {
  policyId: string;
  policyNumber: string;
  customerId: string;
  /** Present only when the issuance carried the confirmed schedule (atomic path). */
  schedule: ScheduleResultDto | null;
}

interface MarketerOptionDto {
  id: string;
  fullName: string;
  ratePercent: number | null;
}



interface CustomerLookupProfileDto {
  id: string;
  fullName: string;
  firstName: string | null;
  lastName: string | null;
  nationalId: string | null;
  mobile: string | null;
  emergencyMobile: string | null;
  address: string | null;
  postalCode: string | null;
  isProfileComplete: boolean;
  kind: CustomerKind;
  passportNumber: string | null;
  passportExpiry: string | null;
}

interface CustomerLookupResultDto {
  found: boolean;
  customer: CustomerLookupProfileDto | null;
  policyCount: number;
}

interface CustomerCreditReportDto {
  report: CreditReportDto | null;
  isReusableForIssuance: boolean;
  validUntilUtc: string | null;
  failedStandaloneInvitationId: string | null;
}

interface ScheduleInstallmentDto {
  seqNo: number;
  dueDate: string;
  amount: number;
}

interface ScheduleResultDto {
  policyId: string;
  exceedsMaxInstallments: boolean;
  installments: ScheduleInstallmentDto[];
}

/** Dry-run answer of POST /policies/schedule-preview — no policy exists yet. */
interface SchedulePreviewDto {
  exceedsMaxInstallments: boolean;
  totalReceivable: number;
  downPayment: number;
  totalInstallments: number;
  installments: ScheduleInstallmentDto[];
}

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

type MethodType = "Cash" | "BankTransfer" | "Cheque" | "PosDirect";

/** Step 4 (اعتبارسنجی) only exists on the installment path; cash jumps 2 → 5. When the
 * platform owner switches verification off (see verification-status endpoint), installment
 * policies stamp RequiresVerification=false at creation and skip 4 the same way. */
type Step = 1 | 2 | 3 | 4 | 5;

type PaymentType = "installment" | "cash";

interface WizardDraft {
  step: Step;
  form: FormState;
  plate: PlateParts;
  nationalIdInput: string;
  serialInput: string;
  manualEntry: boolean;
  manualNumberInput: string;
  paymentType: PaymentType;
  marketerId: string;
  installmentCount: string;
  downPayment: string;
  downPaymentTouched: boolean;
  deferDp: boolean;
  deferDpDate: string;
}

const TODAY = todayIsoLocal();

const STEP_LABELS: Record<Step, string> = {
  1: "مشتری",
  2: "بیمه‌نامه",
  3: "اقساط",
  4: "اعتبارسنجی",
  5: "دریافت و ثبت نهایی",
};

const METHOD_LABELS: Record<MethodType, string> = {
  Cash: "نقدی",
  BankTransfer: "واریز بانکی",
  Cheque: "چک",
  PosDirect: "پوز مستقیم بیمه‌گر",
};

interface FormState {
  customerKind: CustomerKind;
  customerFirstName: string;
  customerLastName: string;
  customerMobile: string;
  customerEmergencyMobile: string;
  customerNationalId: string;
  customerPassportNumber: string;
  customerPassportExpiry: string;
  customerAddress: string;
  customerPostalCode: string;
  insuranceLineId: string;
  guarantorName: string;
  guarantorMobile: string;
  insurerName: string;
  propertyAddress: string;
  propertyPostalCode: string;
  occupationId: string;
  netPremium: string;
  /** عوارض قانونی — اختیاری. از مبلغ حق بیمه جدا است و در «مبلغ کل دریافتی» جمع می‌شود،
   * ولی هرگز پایهٔ پورسانت بازاریاب نیست (Policy.Levies در بک‌اند). */
  levies: string;
  serviceFee: string;
  issueDate: string;
  startDate: string;
  endDate: string;
  vin: string;
  chassis: string;
  engineNumber: string;
  vehicleType: string;
  manufactureYear: string;
}

const EMPTY: FormState = {
  customerKind: "Iranian" as CustomerKind,
  customerFirstName: "",
  customerLastName: "",
  customerMobile: "",
  customerEmergencyMobile: "",
  customerNationalId: "",
  customerPassportNumber: "",
  customerPassportExpiry: "",
  customerAddress: "",
  customerPostalCode: "",
  insuranceLineId: "",
  guarantorName: "",
  guarantorMobile: "",
  insurerName: "",
  propertyAddress: "",
  propertyPostalCode: "",
  occupationId: "",
  netPremium: "",
  levies: "",
  serviceFee: "",
  issueDate: TODAY,
  startDate: TODAY,
  endDate: addOneJalaliYear(TODAY) ?? "",
  vin: "",
  chassis: "",
  engineNumber: "",
  vehicleType: "",
  manufactureYear: "",
};

/** The issuance wizard (owner decision 2026-08-28): everything starts with the customer's national
 * ID (step 1), then the policy is issued in full (step 2), then the schedule — down payment plus
 * installments — is generated right here (step 3), and the wizard finishes only after the defined
 * down payment is actually received (step 4); with no down payment at all the agent finalizes
 * straight after reviewing the file summary. Replaces the old single-page form and its
 * "issue now, schedule later from a separate page" detour. */
export function NewPolicyPage() {
  const tabKey = useTabKey();
  const setDirty = useTabsStore((s) => s.setDirty);
  const setTitle = useTabsStore((s) => s.setTitle);
  const openTab = useTabsStore((s) => s.openTab);

  const [step, setStep] = useState<Step>(1);
  const [form, setForm] = useState<FormState>(EMPTY);
  const [lines, setLines] = useState<InsuranceLineDto[] | null>(null);
  const [occupations, setOccupations] = useState<OccupationOptionDto[] | null>(null);
  const [occupationQuery, setOccupationQuery] = useState("");
  const [occupationOpen, setOccupationOpen] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);

  // Step 1 — national-ID lookup. customerMode records which path the agent took: an existing
  // customer found by the lookup, or inline registration for a valid-but-unknown ID.
  const [nationalIdInput, setNationalIdInput] = useState("");
  const [lookupLoading, setLookupLoading] = useState(false);
  const [lookupCustomer, setLookupCustomer] = useState<CustomerLookupProfileDto | null>(null);
  const [lookupPolicyCount, setLookupPolicyCount] = useState(0);
  const [customerMode, setCustomerMode] = useState<"none" | "existing" | "new">("none");
  // Step 1 — guarantor (ضامن تاییدیه مشتری). Optional name + mobile of the person who vouches
  // for the customer. Captured in step 1 together with the customer, shown in the customer file.
  // Phase 2B-1 — when the local lookup misses, the same national ID goes to the network lookup so
  // the agent sees the person's cross-agency status under the new-customer form (non-blocking).
  const [networkNationalId, setNetworkNationalId] = useState<string | null>(null);
  const networkLookup = useNetworkRiskLookup(networkNationalId === null ? null : { nationalId: networkNationalId });
  // Step 1's credit status strip — tells the agent up front whether step 4 will reuse a fresh
  // report (no fee, no new inquiry) or needs one (owner decision 2026-09-03).
  const [creditStatus, setCreditStatus] = useState<CustomerCreditReportDto | null>(null);
  // Set after «ثبت مشتری و ارسال لینک اعتبارسنجی»: the portal link just went out by SMS, so the
  // neutral "no fresh report" strip would read wrong without this confirmation next to it.
  const [linkSentMobile, setLinkSentMobile] = useState<string | null>(null);
  const [registering, setRegistering] = useState(false);

  useEffect(() => {
    const customerId = lookupCustomer?.id;
    if (customerMode !== "existing" || !customerId) {
      setCreditStatus(null);
      return;
    }
    let cancelled = false;
    api
      .get<CustomerCreditReportDto>(`/portal/invitations/customer/${customerId}/credit-report`)
      .then((data) => !cancelled && setCreditStatus(data))
      .catch(() => !cancelled && setCreditStatus(null));
    return () => {
      cancelled = true;
    };
  }, [customerMode, lookupCustomer?.id]);

  // docs/TASK-24-POLICY-NUMBER.md §2 — the number is composed from three locked segments plus one
  // editable serial, unless the "ورود دستی شمارهٔ کامل" escape hatch is on.
  const [suggestion, setSuggestion] = useState<PolicyNumberSuggestionDto | null>(null);
  const [suggestionLoading, setSuggestionLoading] = useState(false);
  // A line can have several codes (coverage types); the settings page marks one as default and the
  // agency may pick another here — the composed number uses whichever is selected.
  const [lineCode, setLineCode] = useState<string | null>(null);
  const [serialInput, setSerialInput] = useState("");
  const [manualEntry, setManualEntry] = useState(false);
  const [manualNumberInput, setManualNumberInput] = useState("");
  const [gapConfirmed, setGapConfirmed] = useState(false);
  const [gapPrompt, setGapPrompt] = useState<string[] | null>(null);

  // docs/TASK-24-POLICY-NUMBER.md §6 — non-blocking cross-checks, relevant only to the manual
  // escape hatch (the structured form's segments can't disagree by construction).
  const [numberWarnings, setNumberWarnings] = useState<string[]>([]);
  const [numberWarningsConfirmed, setNumberWarningsConfirmed] = useState(false);
  const [mismatchPrompt, setMismatchPrompt] = useState<string[] | null>(null);

  const [plate, setPlate] = useState<PlateParts>(EMPTY_PLATE);

  // Step 3 — the schedule. Owner decision 2026-12-13: step 3 is a DRY RUN. The policy row is
  // created only when the operator confirms, together with its installments, in one transaction —
  // so steps 1 and 2 stay freely revisitable and no orphan policy is left behind.
  const [created, setCreated] = useState<CreatePolicyResultDto | null>(null);
  const [installmentCount, setInstallmentCount] = useState("");
  const [downPayment, setDownPayment] = useState("");
  const [downPaymentTouched, setDownPaymentTouched] = useState(false);
  const [preview, setPreview] = useState<SchedulePreviewDto | null>(null);
  const [scheduling, setScheduling] = useState(false);
  const [scheduleResult, setScheduleResult] = useState<ScheduleResultDto | null>(null);
  const [scheduledDownPayment, setScheduledDownPayment] = useState(0);
  // What the /schedule call ACTUALLY sent for the down payment — snapshot at generate-time, not
  // the live toggle, so «ثبت نهایی» reflects the saved contract (same idea as scheduledDownPayment).
  const [scheduledDeferred, setScheduledDeferred] = useState(false);
  const [scheduledDeferredDate, setScheduledDeferredDate] = useState<string | null>(null);

  // The owner's live verification switch (platform payment settings). When off, an installment
  // policy stamps RequiresVerification=false at creation and the wizard skips step 4 (3 → 5),
  // exactly like the cash path — no chain, no fee, no gateway. Defaults to true so the wizard
  // never renders the 3 → 5 jump before the first status call answers. Re-read on every step
  // transition, not just at mount: the owner may flip the switch in another tab mid-session, and
  // a stale "on" is exactly what used to strand operators on step 4 (incident 2026-10-06 —
  // the read also 403'd for agency accounts until the controller's class-level policy moved).
  const [verificationEnabled, setVerificationEnabled] = useState(true);
  const loadVerificationStatus = useCallback(() => {
    api
      .get<{ verificationEnabled: boolean }>("/platform/payment/verification-status")
      .then((s) => setVerificationEnabled(s.verificationEnabled))
      .catch(() => setVerificationEnabled(true));
  }, []);
  useEffect(() => {
    loadVerificationStatus();
  }, [step, loadVerificationStatus]);
  // If the switch goes off while the operator sits on step 4, release the screen the same way the
  // step-3 button would: jump straight to the down-payment receipt. The server gates accept it
  // too (VerificationGateActiveAsync honors the live switch), so a policy stuck mid-chain finishes
  // like a cash issuance instead of demanding the customer's contract approval forever.
  useEffect(() => {
    if (step === 4 && created && scheduleResult && !verificationEnabled) setStep(5);
  }, [step, created, scheduleResult, verificationEnabled]);

  // Step 4 — down-payment receipt + finalize, same shape as SchedulePolicyPage's receipt block.
  const [cashBoxes, setCashBoxes] = useState<CashBoxDto[]>([]);
  const [bankAccounts, setBankAccounts] = useState<BankAccountDto[]>([]);
  const [receivePaidOn, setReceivePaidOn] = useState(TODAY);
  const [receiveMethodType, setReceiveMethodType] = useState<MethodType>("Cash");
  const [receiveCashBoxId, setReceiveCashBoxId] = useState("");
  const [receiveBankAccountId, setReceiveBankAccountId] = useState("");
  const [receiveReferenceNo, setReceiveReferenceNo] = useState("");
  const [receiving, setReceiving] = useState(false);
  const [received, setReceived] = useState(false);
  const [deferDp, setDeferDp] = useState(false);
  const defaultDeferredDate = addDaysIsoLocal(14);
  const [deferDpDate, setDeferDpDate] = useState(defaultDeferredDate);
  const [chequeNumber, setChequeNumber] = useState("");
  const [chequeBankName, setChequeBankName] = useState("");
  const [chequeDueDate, setChequeDueDate] = useState(TODAY);
  const [chequePresenterName, setChequePresenterName] = useState("");
  const [finalized, setFinalized] = useState(false);

  // Step 2's نقدی/اقساطی choice (owner decision 2026-09-01) — it decides the whole tail of the
  // wizard: cash goes straight to the full-payment receipt, installment goes through scheduling
  // and the portal verification chain.
  const [paymentType, setPaymentType] = useState<PaymentType>("installment");
  const [verificationRejected, setVerificationRejected] = useState(false);

  // بازاریاب معرف — optional at issuance (a policy may be issued before a marketer is known).
  // Options carry the rate for the selected line so the operator sees whether commission will
  // actually accrue; the server locks the rate itself, never trusting this list. Wiped when the
  // line changes, because rates are per insurance line.
  const [marketerId, setMarketerId] = useState("");
  const [marketerOptions, setMarketerOptions] = useState<MarketerOptionDto[] | null>(null);
  const [marketerOptionsError, setMarketerOptionsError] = useState<string | null>(null);

  // Draft survival across refresh — steps 1-3 are safe to restore now that the policy row is born
  // only when the schedule is CONFIRMED (owner decision 2026-12-13); from that click on (`created`)
  // the draft is dropped so re-running the wizard can never duplicate an issued policy.
  const [draft, setDraft, clearDraft] = useDraftState<WizardDraft | null>("wizard", null);
  const [draftRestored, setDraftRestored] = useState(false);

  // One-click renewal: the renewals page opens this tab with the watch's line and customer, so the
  // wizard starts pre-filled and, once the new policy is saved, the watch is closed against it.
  const renewal = useTabsStore((s) => s.tabs.find((t) => t.key === tabKey))?.payload as
    | { renewalWatchId?: string; insuranceLineId?: string; nationalId?: string | null }
    | undefined;

  useEffect(() => {
    if (renewal?.renewalWatchId) {
      clearDraft();
      if (renewal.insuranceLineId) setForm((f) => ({ ...f, insuranceLineId: renewal.insuranceLineId! }));
      if (renewal.nationalId) setNationalIdInput(renewal.nationalId);
    } else if (draft === null || draft.step > 3) {
      clearDraft();
    } else {
      setForm(draft.form);
      setPlate(draft.plate);
      setNationalIdInput(draft.nationalIdInput);
      setSerialInput(draft.serialInput);
      setManualEntry(draft.manualEntry);
      setManualNumberInput(draft.manualNumberInput);
      setPaymentType(draft.paymentType);
      setMarketerId(draft.marketerId ?? "");
      setInstallmentCount(draft.installmentCount ?? "");
      setDownPayment(draft.downPayment ?? "");
      setDownPaymentTouched(draft.downPaymentTouched ?? false);
      setDeferDp(draft.deferDp ?? false);
      setDeferDpDate(draft.deferDpDate ?? defaultDeferredDate);
      setStep(draft.step);
    }
    setDraftRestored(true);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  useEffect(() => {
    if (!draftRestored) return;
    // Once the policy exists server-side (`created`) or the wizard is finished, the draft must
    // not survive — restoring it would re-issue an already-issued policy.
    if (finalized || created !== null || step > 3) {
      clearDraft();
      return;
    }
    setDraft({
      step,
      form,
      plate,
      nationalIdInput,
      serialInput,
      manualEntry,
      manualNumberInput,
      paymentType,
      marketerId,
      installmentCount,
      downPayment,
      downPaymentTouched,
      deferDp,
      deferDpDate,
    });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [draftRestored, step, form, plate, nationalIdInput, serialInput, manualEntry, manualNumberInput, paymentType, marketerId, installmentCount, downPayment, downPaymentTouched, deferDp, deferDpDate]);

  useEffect(() => {
    api
      .get<InsuranceLineDto[]>("/insurance-lines")
      .then(setLines)
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در بارگذاری رشتههای بیمه"));
  }, []);

  useEffect(() => {
    api
      .get<OccupationOptionDto[]>("/occupations")
      .then(setOccupations)
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در بارگذاری مشاغل"));
  }, []);

  useEffect(() => {
    if (!form.insuranceLineId || !form.issueDate) {
      setMarketerOptions(null);
      setMarketerOptionsError(null);
      return;
    }

    let alive = true;
    setMarketerOptionsError(null);
    api
      .get<MarketerOptionDto[]>(
        `/policies/marketer-options?insuranceLineId=${form.insuranceLineId}&onDate=${form.issueDate}`,
      )
      .then((list) => {
        if (alive) setMarketerOptions(list);
      })
      .catch((err) => {
        if (!alive) return;
        setMarketerOptions([]);
        setMarketerOptionsError(err instanceof ApiError ? err.message : "خطا در بارگذاری بازاریاب‌ها");
      });

    return () => {
      alive = false;
    };
  }, [form.insuranceLineId, form.issueDate]);

  const selectedLine = lines?.find((l) => l.id === form.insuranceLineId) ?? null;
  const selectedMarketer = marketerOptions?.find((m) => m.id === marketerId) ?? null;

  useEffect(() => {
    if (manualEntry || !form.insuranceLineId || !form.issueDate) {
      return;
    }
    setSuggestionLoading(true);
    api
      .get<PolicyNumberSuggestionDto>(
        `/policies/number-suggestion?insuranceLineId=${form.insuranceLineId}&issueDate=${form.issueDate}`,
      )
      .then((s) => {
        setSuggestion(s);
        setLineCode(s.lineCodes.find((o) => o.isDefault)?.code ?? s.lineCode);
        setSerialInput((prev) => (prev.trim() ? prev : s.suggestedSerial));
      })
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در دریافت پیشنهاد شمارهٔ بیمه‌نامه"))
      .finally(() => setSuggestionLoading(false));
  }, [form.insuranceLineId, form.issueDate, manualEntry]);

  const composedNumber = useMemo(() => {
    if (!suggestion?.canCompose || !serialInput.trim()) {
      return null;
    }
    const padded = serialInput.trim().padStart(suggestion.serialLength, "0");
    return [lineCode ?? suggestion.lineCode, suggestion.agencyCode, suggestion.yearDisplay, padded].join(
      suggestion.separator,
    );
  }, [suggestion, serialInput, lineCode]);

  // §3 — a gap between the suggested next serial and what the user actually typed usually means a
  // policy was issued in Fanavaran but never entered here.
  const gapWarning = useMemo(() => {
    if (!suggestion || manualEntry || !serialInput.trim()) {
      return null;
    }
    const entered = Number(serialInput.trim());
    const suggested = Number(suggestion.suggestedSerial);
    if (!Number.isFinite(entered) || !Number.isFinite(suggested) || entered <= suggested) {
      return null;
    }
    const missing: string[] = [];
    for (let n = suggested; n < entered; n++) {
      missing.push(n.toString().padStart(suggestion.serialLength, "0"));
    }
    return missing;
  }, [suggestion, serialInput, manualEntry]);

  const gapWarningKey = gapWarning?.join(",") ?? "";

  useEffect(() => {
    setGapConfirmed(false);
  }, [gapWarningKey]);

  const finalPolicyNumber = manualEntry ? manualNumberInput.trim() : (composedNumber ?? "");

  useEffect(() => {
    setNumberWarnings([]);
    setNumberWarningsConfirmed(false);
    if (!manualEntry || !manualNumberInput.trim() || !form.insuranceLineId || !form.issueDate) {
      return;
    }
    const handle = setTimeout(() => {
      const params = new URLSearchParams({
        policyNumber: manualNumberInput.trim(),
        insuranceLineId: form.insuranceLineId,
        issueDate: form.issueDate,
      });
      api
        .get<{ warnings: string[] }>(`/policies/number-warnings?${params.toString()}`)
        .then((r) => setNumberWarnings(r.warnings))
        .catch(() => setNumberWarnings([]));
    }, 400);
    return () => clearTimeout(handle);
  }, [manualEntry, manualNumberInput, form.insuranceLineId, form.issueDate]);

  useEffect(() => {
    setTitle(tabKey, finalPolicyNumber ? `بیمه‌نامه — ${finalPolicyNumber}` : "ثبت بیمه‌نامه");
  }, [finalPolicyNumber, tabKey, setTitle]);

  const formTotalReceivable =
    (Number(form.netPremium) || 0) + (Number(form.levies) || 0) + (Number(form.serviceFee) || 0);

  // Step 3 — suggest the down payment for the entered installment count (the same server-side
  // DownPaymentSuggester, fed from the form because the policy does not exist yet), until the
  // agent overrides it by typing.
  useEffect(() => {
    if (downPaymentTouched) return;
    const count = Number(installmentCount);
    if (!Number.isFinite(count) || count <= 0 || formTotalReceivable <= 0) return;
    const handle = setTimeout(() => {
      api
        .get<number>(`/policies/schedule-suggest-down-payment?installmentCount=${count}&totalReceivable=${formTotalReceivable}`)
        .then((s) => setDownPayment(String(s)))
        .catch((err) => setError(errorMessage(err, "پیشنهاد پیش‌پرداخت دریافت نشد؛ مبلغ را دستی وارد کنید.")));
    }, 300);
    return () => clearTimeout(handle);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [installmentCount, downPaymentTouched, formTotalReceivable]);

  // Step 5 — cash boxes / bank accounts are only needed once the receipt form is reachable.
  useEffect(() => {
    if (step !== 5) return;
    api
      .get<CashBoxDto[]>("/settings/cash-and-bank/cash-boxes")
      .then((list) => {
        setCashBoxes(list);
        const active = list.find((b) => b.isActive);
        if (active) setReceiveCashBoxId((prev) => prev || active.id);
      })
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در بارگذاری فهرست صندوق‌ها"));
    api
      .get<BankAccountDto[]>("/settings/cash-and-bank/bank-accounts")
      .then(setBankAccounts)
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در بارگذاری فهرست حساب‌های بانکی"));
  }, [step]);

  function update<K extends keyof FormState>(field: K, value: string) {
    const next = { ...form, [field]: value };
    // The end date is derived from StartDate, not IssueDate. A user editing either the start date or
    // restoring an older local draft therefore gets a consistent one-Jalali-year policy duration.
    if (field === "startDate") {
      next.endDate = addOneJalaliYear(value) ?? next.endDate;
    }
    // Step 3 shows a DRY-RUN of figures computed from these fields. An operator who steps back to
    // change the premium (or the period) and returns must not confirm against the OLD numbers, so
    // any change to a scheduling input drops the preview and the confirm button with it.
    if (field === "netPremium" || field === "levies" || field === "serviceFee" || field === "startDate" || field === "endDate") {
      setPreview(null);
    }
    setForm(next);
    setDirty(tabKey, true);
  }

  // Step 1 — the «بررسی» button: normalize the entered key, validate it locally (Iranian OR 996
  // series OR passport — owner decision 2026-09-21), then ask the backend (which normalizes +
  // validates again and searches the plaintext column by the matching key).
  async function runLookup() {
    const normalized = toLatinDigits(nationalIdInput).trim().toUpperCase();
    if (!normalized) {
      setError("کد ملی یا شمارهٔ پاسپورت را وارد کنید.");
      return;
    }
    const docKind = classifyIdentityDoc(normalized);
    if (docKind === "Unknown") {
      setError("کد ملی یا شمارهٔ پاسپورت واردشده معتبر نیست.");
      return;
    }

    setLookupLoading(true);
    setError(null);
    try {
      const res = await api.get<CustomerLookupResultDto>(
        docKind === "Passport"
          ? `/customers/lookup?passportNumber=${encodeURIComponent(normalized)}`
          : `/customers/lookup?nationalId=${encodeURIComponent(normalized)}`,
      );
      if (res.found && res.customer) {
        setLookupCustomer(res.customer);
        setLookupPolicyCount(res.policyCount);
        setCustomerMode("existing");
      } else {
        setLookupCustomer(null);
        setLookupPolicyCount(0);
        setCustomerMode("new");
        // The network-risk pre-check is keyed by national ID only (passport sharing is a later
        // phase) — passport-only customers skip it (rules 15/17: not applicable ≠ empty).
        setNetworkNationalId(docKind === "Passport" ? null : normalized);
        if (docKind === "Passport") {
          setForm((prev) => ({ ...prev, customerKind: "ForeignPassportOnly", customerPassportNumber: normalized }));
        } else {
          setForm((prev) => ({
            ...prev,
            customerKind: docKind === "ForeignResidentNationalId" ? "ForeignResident" : "Iranian",
            customerNationalId: normalized,
          }));
        }
      }
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "بررسی کد ملی ناموفق بود.");
    } finally {
      setLookupLoading(false);
    }
  }

  function backToLookup() {
    setCustomerMode("none");
    setLookupCustomer(null);
    setLookupPolicyCount(0);
    setNetworkNationalId(null);
  }

  function customerFieldsError(): string | null {
    const fullName = `${form.customerFirstName.trim()} ${form.customerLastName.trim()}`.trim();
    if (!fullName) {
      return "نام و نام خانوادگی بیمه‌گذار الزامی است.";
    }
    const firstName = form.customerFirstName.trim();
    const lastName = form.customerLastName.trim();
    if (/^\d+$/.test(toLatinDigits(firstName)) || /^\d+$/.test(toLatinDigits(lastName))) {
      return "نام و نام خانوادگی نمی‌تواند عدد باشد — کد ملی را در فیلد جداگانهٔ آن وارد کنید.";
    }
    // Kind-aware identity validation (owner decision 2026-09-21): each kind demands its own
    // identifier with its own format check — mirrors CustomerCreationService's gates.
    if (form.customerKind === "ForeignPassportOnly") {
      if (!form.customerPassportNumber.trim() || !isValidPassport(form.customerPassportNumber)) {
        return "شمارهٔ پاسپورت بیمه‌گذار الزامی است — حروف لاتین و رقم، حداقل ۵ کاراکتر.";
      }
    } else if (form.customerKind === "ForeignResident") {
      if (!form.customerNationalId.trim()) {
        return "برای اتباع دارای کد ملی، کد ۱۰ رقمی شروع‌شده با ۹۹۶ الزامی است.";
      }
      if (!isForeignResidentId(form.customerNationalId)) {
        return "کد ملی اتباع باید ۱۰ رقم شروع‌شده با ۹۹۶ باشد.";
      }
    } else if (!form.customerNationalId.trim() || !isValidNationalId(form.customerNationalId)) {
      return "کد ملی بیمه‌گذار الزامی است و باید معتبر باشد.";
    }
    if (
      form.customerEmergencyMobile.trim() &&
      form.customerEmergencyMobile.trim() === form.customerMobile.trim()
    ) {
      return "موبایل اضطراری نباید با موبایل اصلی یکسان باشد.";
    }
    if (form.customerPostalCode.trim() && toLatinDigits(form.customerPostalCode.trim()).length !== 10) {
      return "کد پستی بیمه‌گذار باید دقیقاً ۱۰ رقم باشد.";
    }
    if (form.customerAddress.trim() && form.customerAddress.trim().length < 10) {
      return "آدرس بیمه‌گذار باید حداقل ۱۰ کاراکتر باشد.";
    }
    return null;
  }

  function goFromCustomerToPolicy() {
    if (customerMode === "existing" && lookupCustomer) {
      if (paymentType === "installment" && !lookupCustomer.isProfileComplete) {
        setError("برای بیمه‌نامهٔ اقساطی، پروفایل مشتری باید کامل باشد. ابتدا اطلاعات ناقص را تکمیل کنید.");
        return;
      }
      setError(null);
      setStep(2);
      return;
    }
    const problem = customerFieldsError();
    if (problem) {
      setError(problem);
      return;
    }
    setError(null);
    setStep(2);
  }

  // Owner decision 2026-09-03 — a first-time visitor can be credit-checked BEFORE issuance: the
  // customer is registered right here (POST /api/customers) and the portal link goes out in the
  // same action. The wizard then continues on the existing-customer path, and step 4 reuses the
  // fresh report once the customer has paid the fee.
  async function registerAndSendVerificationLink() {
    const problem = customerFieldsError();
    if (problem) {
      setError(problem);
      return;
    }
    if (!form.customerMobile.trim()) {
      setError("برای ارسال لینک اعتبارسنجی، شمارهٔ همراه بیمه‌گذار الزامی است.");
      return;
    }

    setRegistering(true);
    setError(null);
    try {
      const created = await api.post<CustomerLookupResultDto>("/customers", {
        firstName: form.customerFirstName.trim(),
        lastName: form.customerLastName.trim(),
        kind: form.customerKind,
        nationalId:
          form.customerKind !== "ForeignPassportOnly" ? form.customerNationalId.trim() || null : null,
        passportNumber:
          form.customerPassportNumber.trim() ? form.customerPassportNumber.trim().toUpperCase() : null,
        passportExpiry: form.customerPassportExpiry || null,
        mobile: form.customerMobile.trim(),
        emergencyMobile: form.customerEmergencyMobile.trim() || null,
        postalCode: form.customerPostalCode.trim() || null,
        address: form.customerAddress.trim() || null,
        guarantorName: form.guarantorName.trim() || null,
        guarantorMobile: form.guarantorMobile.trim() || null,
      });
      setLookupCustomer(created.customer);
      setLookupPolicyCount(0);
      setCustomerMode("existing");
      await api.post<{ id: string }>("/portal/invitations", { customerId: created.customer!.id });
      setLinkSentMobile(created.customer!.mobile);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "ثبت مشتری یا ارسال لینک اعتبارسنجی ناموفق بود.");
    } finally {
      setRegistering(false);
    }
  }

  async function savePolicy(schedule?: {
    installmentCount: number;
    downPayment: number;
    deferred: boolean;
    deferredDate: string | null;
  }) {
    if (!selectedLine) {
      setError("نوع بیمه‌نامه را انتخاب کنید.");
      return;
    }
    if (!form.endDate) {
      setError("تاریخ پایان الزامی است.");
      return;
    }
    if (!finalPolicyNumber) {
      setError(
        manualEntry
          ? "شمارهٔ بیمه‌نامه را وارد کنید."
          : "کد رشته یا کد نمایندگی تنظیم نشده — از «ورود دستی شمارهٔ کامل» استفاده کنید یا سریال را وارد کنید.",
      );
      return;
    }
    if (gapWarning && gapWarning.length > 0 && !gapConfirmed) {
      setGapPrompt(gapWarning);
      return;
    }
    if (numberWarnings.length > 0 && !numberWarningsConfirmed) {
      setMismatchPrompt(numberWarnings);
      return;
    }
    const isNew = customerMode !== "existing";
    if (isNew) {
      const problem = customerFieldsError();
      if (problem) {
        setError(problem);
        return;
      }
    }
    if (selectedLine.requiresVehicle && !isPlateFilled(plate)) {
      setError("شماره پلاک کامل نیست — در گام ۲ پلاک را کامل کنید.");
      return;
    }
    if (selectedLine.requiresOccupation && !form.occupationId) {
      setError("شغل بیمه شده را در گام ۲ انتخاب کنید.");
      return;
    }
    if (form.manufactureYear.trim()
      && Number.isNaN(normalizeVehicleManufactureYear(form.manufactureYear.trim()) ?? Number.NaN)) {
      setError("سال ساخت خودرو معتبر نیست؛ سال شمسی یا میلادی وارد کنید.");
      return;
    }

    // When the agent manually edits the end date (e.g., a 2-month policy instead of the default 1-year),
    // the draft preserves that value and savePolicy sends it as-is. If no manual value exists, fall
    // back to auto-calculating from the start date so the server always receives a valid end date.
    var endDate = form.endDate || addOneJalaliYear(form.startDate);
    if (!endDate) {
      setError("تاریخ شروع معتبر نیست؛ تاریخ پایان قابل محاسبه نیست.");
      return;
    }

    setSaving(true);
    setError(null);
    try {
      const createdResult = await api.post<CreatePolicyResultDto>("/policies", {
        policyNumber: finalPolicyNumber,
        pnManualEntry: manualEntry,
        insuranceLineId: form.insuranceLineId,
        customerId: customerMode === "existing" && lookupCustomer ? lookupCustomer.id : null,
        customerFullName: isNew
          ? `${form.customerFirstName.trim()} ${form.customerLastName.trim()}`.trim()
          : (lookupCustomer?.fullName ?? null),
        customerFirstName: isNew ? (form.customerFirstName.trim() || null) : null,
        customerLastName: isNew ? (form.customerLastName.trim() || null) : null,
        customerMobile: isNew && form.customerMobile.trim() ? form.customerMobile.trim() : null,
        customerEmergencyMobile:
          isNew && form.customerEmergencyMobile.trim() ? form.customerEmergencyMobile.trim() : null,
        customerKind: isNew ? form.customerKind : undefined,
        customerNationalId:
          isNew && form.customerKind !== "ForeignPassportOnly" && form.customerNationalId.trim()
            ? form.customerNationalId.trim()
            : null,
        customerPassportNumber:
          isNew && form.customerPassportNumber.trim() ? form.customerPassportNumber.trim().toUpperCase() : null,
        customerPassportExpiry: isNew && form.customerPassportExpiry ? form.customerPassportExpiry : null,
        customerAddress: isNew && form.customerAddress.trim() ? form.customerAddress.trim() : null,
        customerPostalCode: isNew && form.customerPostalCode.trim() ? form.customerPostalCode.trim() : null,
        vehicle:
          selectedLine.requiresVehicle || isPlateFilled(plate)
            ? {
                plate: null,
                vin: form.vin.trim() || null,
                chassis: form.chassis.trim() || null,
                make: null,
                model: null,
                year: null,
                plateType: plate.plateType,
                plateTwoDigit: plate.twoDigit || null,
                plateLetter: plate.letter || null,
                plateThreeDigit: plate.threeDigit || null,
                plateIranCode: plate.iranCode || null,
                engineNumber: form.engineNumber.trim() || null,
                vehicleType: form.vehicleType.trim() || null,
                manufactureYear: form.manufactureYear.trim()
                  ? normalizeVehicleManufactureYear(form.manufactureYear.trim())
                  : null,
              }
            : null,
        property: selectedLine.requiresProperty
          ? {
              address: form.propertyAddress,
              postalCode: form.propertyPostalCode || null,
              type: null,
              value: null,
              occupationId: selectedLine.requiresOccupation ? form.occupationId || null : null,
            }
          : null,
        issueDate: form.issueDate,
        startDate: form.startDate,
        endDate,
        netPremium: Number(form.netPremium) || 0,
        levies: Number(form.levies) || 0,
        serviceFee: Number(form.serviceFee) || 0,
        customerGuarantorName: form.guarantorName.trim() || null,
        customerGuarantorMobile: form.guarantorMobile.trim() || null,
        previousInsurer: null,
        isRenewal: Boolean(renewal?.renewalWatchId),
        paymentType,
        marketerId: marketerId || null,
        insurerName: form.insurerName.trim() || null,
        // The confirmed schedule travels with the issuance: the policy, its installments and both
        // commission ledgers commit in one transaction (owner decision 2026-12-13).
        downPayment: schedule ? schedule.downPayment : null,
        installmentCount: schedule ? schedule.installmentCount : null,
        downPaymentDueDate: schedule?.deferred ? schedule.deferredDate : null,
      });
      setCreated(createdResult);
      if (renewal?.renewalWatchId) {
        // Close the renewal watch against the policy just issued. The policy already exists, so a
        // failure here must not block the wizard — the watch can still be closed by hand.
        api
          .post(`/renewal-watches/${renewal.renewalWatchId}/convert`, { policyId: createdResult.policyId })
          .catch(() => setError("بیمه‌نامه ثبت شد، ولی پیگیری تمدید بسته نشد. آن را از صفحهی تمدیدها ببندید."));
      }
      if (schedule) {
        setScheduleResult(
          createdResult.schedule ?? {
            policyId: createdResult.policyId,
            exceedsMaxInstallments: preview?.exceedsMaxInstallments ?? false,
            installments: preview?.installments ?? [],
          },
        );
        setScheduledDownPayment(schedule.downPayment);
        setScheduledDeferred(schedule.deferred);
        setScheduledDeferredDate(schedule.deferred ? schedule.deferredDate : null);
        setStep(verificationEnabled ? 4 : 5);
      } else {
        setStep(5);
      }
      setDirty(tabKey, true); // the wizard is still mid-flight (receipt pending)
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "ثبت بیمه‌نامه ناموفق بود.");
    } finally {
      setSaving(false);
    }
  }

  // Step 3 — dry run. Nothing is written here: the operator reviews the exact installments first,
  // and only «تأیید و ثبت بیمه‌نامه» issues the policy plus that same schedule in one transaction.
  async function previewSchedule() {
    const count = Number(installmentCount);
    if (!Number.isFinite(count) || count <= 0) {
      setError("تعداد اقساط باید مثبت باشد.");
      return;
    }
    if (formTotalReceivable <= 0) {
      setError("مبلغ کل باید مثبت باشد.");
      return;
    }
    const endDate = form.endDate || addOneJalaliYear(form.startDate);
    if (!endDate) {
      setError("تاریخ شروع معتبر نیست؛ تاریخ پایان قابل محاسبه نیست.");
      return;
    }

    setScheduling(true);
    setError(null);
    try {
      const result = await api.post<SchedulePreviewDto>("/policies/schedule-preview", {
        netPremium: Number(form.netPremium) || 0,
        levies: Number(form.levies) || 0,
        serviceFee: Number(form.serviceFee) || 0,
        startDate: form.startDate,
        endDate,
        downPayment: Number(downPayment) || 0,
        installmentCount: count,
      });
      setPreview(result);
    } catch (err) {
      setPreview(null);
      setError(err instanceof ApiError ? err.message : "پیش‌نمایش اقساط ناموفق بود.");
    } finally {
      setScheduling(false);
    }
  }

  function confirmSchedule() {
    if (!preview) return;
    savePolicy({
      installmentCount: Number(installmentCount),
      downPayment: Number(downPayment) || 0,
      deferred: deferDp,
      deferredDate: deferDp ? deferDpDate : null,
    });
  }

  async function receiveDownPayment() {
    if (!created) return;
    if ((receiveMethodType === "Cash" || receiveMethodType === "Cheque") && !receiveCashBoxId) {
      setError("انتخاب صندوق الزامی است.");
      return;
    }
    if (receiveMethodType === "BankTransfer" && !receiveBankAccountId) {
      setError("انتخاب حساب بانکی الزامی است.");
      return;
    }
    if (receiveMethodType === "Cheque" && (!chequeNumber.trim() || !chequeBankName.trim() || !chequePresenterName.trim())) {
      setError("شمارهٔ چک، بانک عامل و نام تحویل‌دهنده الزامی است.");
      return;
    }

    setReceiving(true);
    setError(null);
    try {
      await api.post(`/policies/${created.policyId}/receive-down-payment`, {
        paidOn: receivePaidOn,
        referenceNo: receiveReferenceNo.trim() || null,
        methodType: receiveMethodType,
        cashBoxId: receiveMethodType === "Cash" || receiveMethodType === "Cheque" ? receiveCashBoxId : null,
        bankAccountId: receiveMethodType === "BankTransfer" ? receiveBankAccountId : null,
        cheque:
          receiveMethodType === "Cheque"
            ? {
                chequeNumber: chequeNumber.trim(),
                bankName: chequeBankName.trim(),
                dueDate: chequeDueDate,
                presenterName: chequePresenterName.trim(),
                cashBoxId: receiveCashBoxId,
              }
            : null,
      });
      setReceived(true);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "ثبت دریافت پیشپرداخت ناموفق بود.");
    } finally {
      setReceiving(false);
    }
  }

  // Step 5, cash path — the whole policy is settled in one shot (record-full-payment), reusing
  // the same method/cash-box/cheque form the down-payment receipt uses.
  async function recordFullPayment() {
    if (!created) return;
    const total = (Number(form.netPremium) || 0) + (Number(form.levies) || 0) + (Number(form.serviceFee) || 0);
    if (total <= 0) {
      setError("مبلغ کل باید مثبت باشد.");
      return;
    }
    if ((receiveMethodType === "Cash" || receiveMethodType === "Cheque") && !receiveCashBoxId) {
      setError("انتخاب صندوق الزامی است.");
      return;
    }
    if (receiveMethodType === "BankTransfer" && !receiveBankAccountId) {
      setError("انتخاب حساب بانکی الزامی است.");
      return;
    }
    if (receiveMethodType === "Cheque" && (!chequeNumber.trim() || !chequeBankName.trim() || !chequePresenterName.trim())) {
      setError("شمارهٔ چک، بانک عامل و نام تحویل‌دهنده الزامی است.");
      return;
    }

    setReceiving(true);
    setError(null);
    try {
      await api.post(`/policies/${created.policyId}/record-full-payment`, {
        amount: total,
        paidOn: receivePaidOn,
        method: METHOD_LABELS[receiveMethodType],
        referenceNo: receiveReferenceNo.trim() || null,
        methodType: receiveMethodType,
        cashBoxId: receiveMethodType === "Cash" || receiveMethodType === "Cheque" ? receiveCashBoxId : null,
        bankAccountId: receiveMethodType === "BankTransfer" ? receiveBankAccountId : null,
        cheque:
          receiveMethodType === "Cheque"
            ? {
                chequeNumber: chequeNumber.trim(),
                bankName: chequeBankName.trim(),
                dueDate: chequeDueDate,
                presenterName: chequePresenterName.trim(),
                cashBoxId: receiveCashBoxId,
              }
            : null,
      });
      setReceived(true);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "ثبت پرداخت کامل ناموفق بود.");
    } finally {
      setReceiving(false);
    }
  }

  // Owner decision 2026-08-28: «ثبت نهایی» only enables once the defined down payment has actually
  // been received; with no down payment at all the agent finalizes right after reviewing the file
  // summary above. The cash path needs its one full payment recorded instead.
  // Deferred collection (owner decision 2026-11-02): when the schedule was generated with a
  // promised DP due date, finalize is allowed WITHOUT the receipt — the server's finalize gate
  // accepts it (FinalizationReadinessErrorAsync skips the DP check when DownPaymentDueDate is set),
  // and the promise surfaces in «امروز» for follow-up.
  const canFinalize =
    paymentType === "cash"
      ? received
      : scheduleResult !== null && (scheduledDownPayment <= 0 || received || scheduledDeferred);

  const stepOrder: Step[] =
    paymentType === "cash"
      ? [1, 2, 5]
      : verificationEnabled
        ? [1, 2, 3, 4, 5]
        // Installment with the owner's switch off: the schedule step still happens (creation
        // jumps to 3 unconditionally), only the verification step is skipped — 3 → 5, exactly
        // what the "next" button does. Listing 3 keeps the stepper highlight honest.
        : [1, 2, 3, 5];
  const stepIndex = stepOrder.indexOf(step);

  function openPolicyFile() {
    if (!created) return;
    openTab({
      navType: "policy-file",
      page: "policy-file",
      kind: "multi-record",
      recordId: created.policyId,
      title: created.policyNumber,
      payload: { policyId: created.policyId },
    });
  }

  async function finalize() {
    if (!canFinalize || !created) return;
    const policyId = created.policyId;
    try {
      await api.post(`/policies/${policyId}/finalize`);
      setFinalized(true);
      setDirty(tabKey, false);
      openPolicyFile();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "ثبت نهایی بیمه‌نامه ناموفق بود.");
    }
  }

  function reset() {
    clearDraft();
    setStep(1);
    setForm(EMPTY);
    setMarketerId("");
    setError(null);
    setSaving(false);
    setNationalIdInput("");
    setLookupLoading(false);
    setLookupCustomer(null);
    setLookupPolicyCount(0);
    setCustomerMode("none");
    setSuggestion(null);
    setSerialInput("");
    setManualEntry(false);
    setManualNumberInput("");
    setGapConfirmed(false);
    setGapPrompt(null);
    setNumberWarnings([]);
    setNumberWarningsConfirmed(false);
    setMismatchPrompt(null);
    setPlate(EMPTY_PLATE);
    setCreated(null);
    setInstallmentCount("");
    setDownPayment("");
    setDownPaymentTouched(false);
    setScheduling(false);
    setPreview(null);
    setScheduleResult(null);
    setScheduledDownPayment(0);
    setScheduledDeferred(false);
    setScheduledDeferredDate(null);
    setReceivePaidOn(TODAY);
    setReceiveMethodType("Cash");
    setReceiveCashBoxId("");
    setReceiveBankAccountId("");
    setReceiveReferenceNo("");
    setReceiving(false);
    setReceived(false);
    setChequeNumber("");
    setChequeBankName("");
    setChequeDueDate(TODAY);
    setChequePresenterName("");
    setFinalized(false);
    setPaymentType("installment");
    setVerificationRejected(false);
    setDirty(tabKey, false);
    setTitle(tabKey, "ثبت بیمه‌نامه");
  }

  return (
    <div>
      <h2 className="mb-1 text-xl font-extrabold tracking-tight text-(--ice)">
        ثبت <em className="font-extralight not-italic text-(--ice-2)">بیمه‌نامهٔ جدید</em>
      </h2>
      <div className="mb-4.5 text-[12.5px] text-(--ice-3)">
        کد ملی ← بیمه‌نامه ← اقساط ← اعتبارسنجی ← دریافت پیشپرداخت و ثبت نهایی
      </div>

      <div className="mb-5 flex flex-wrap items-center gap-1.5">
        {stepOrder.map((s, i) => (
          <div key={s} className="flex items-center gap-1.5">
            {i > 0 && <div className="h-px w-5 bg-(--edge-2)" />}
            <div
              className={
                s === step
                  ? "rounded-full border border-(--mint) bg-(--mint) px-3 py-1 text-[11.5px] font-bold text-(--on-mint)"
                  : i < stepIndex
                    ? "rounded-full border border-(--mint)/40 bg-(--mint)/10 px-3 py-1 text-[11.5px] font-semibold text-(--mint)"
                    : "rounded-full border border-(--edge-2) bg-(--btn-bg) px-3 py-1 text-[11.5px] font-semibold text-(--ice-3)"
              }
            >
              گام {fa(i + 1)} — {STEP_LABELS[s]}
            </div>
          </div>
        ))}
      </div>

      <ErrorBanner message={error} className="mb-4.5 text-[12.5px]" />

      {step === 1 && (
        <div className="rounded-(--r-lg) border border-(--edge) bg-(--pane) p-5">
          <div className="mb-3 text-[13.5px] font-bold text-(--ice)">مشتری را با کد ملی یا پاسپورت پیدا کنید</div>
          <div className="mb-3 text-[11.5px] leading-relaxed text-(--ice-3)">
            کد ملی ایرانی/اتباع (سری ۹۹۶) یا شمارهٔ پاسپورت اتباع بدون کد ملی — سیستم نوع سند را خودش تشخیص می‌دهد.
          </div>
          <div className="grid grid-cols-[1fr_auto] items-end gap-2">
            <div>
              <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">کد ملی / پاسپورت بیمه‌گذار</label>
              <input
                value={nationalIdInput}
                onChange={(e) => setNationalIdInput(toLatinDigits(e.target.value).toUpperCase().replace(/[^\dA-Z]/g, "").slice(0, 15))}
                placeholder="۰۰۷۲۳۴۵۴۵۳ یا A12345678"
                dir="ltr"
                className={`${INPUT_CLASS} text-[14px] tabular-nums`}
              />
            </div>
            <button type="button" onClick={runLookup} disabled={lookupLoading} className={BTN_PRIMARY}>
              {lookupLoading ? "در حال بررسی..." : "بررسی"}
            </button>
          </div>

          {/* معرف — owner requirement: the introducer's name AND mobile are captured here, in
              step 1, together with the customer. Rendered outside both customer paths so it shows
              for an existing customer and for a brand-new one alike. */}
          <div className="mt-4 rounded-(--r) border border-(--edge-2) bg-(--fld) p-4">
            <div className="mb-2 flex items-center justify-between gap-2">
              <div className="text-[12.5px] font-semibold text-(--ice)">
                ضامن تاییدیه مشتری (اختیاری)
              </div>
              {form.guarantorName && (
                <div className="text-[11.5px] text-(--mint)">
                  ثبت‌شده: <b>{form.guarantorName}</b> —{" "}
                  <span className="tabular-nums">{form.guarantorMobile}</span>
                </div>
              )}
            </div>

            <div className="mb-2.5 grid grid-cols-2 gap-3">
              <div className="flex flex-col gap-1">
                <label className="text-xs font-medium text-(--ice-3)">نام ضامن تاییدیه</label>
                <input
                  className="px-3 py-2 border rounded text-sm"
                  value={form.guarantorName}
                  onChange={(e) => update("guarantorName", e.target.value)}
                  placeholder="نام کسی که مشتری را تایید می‌کند"
                />
              </div>
              <div className="flex flex-col gap-1">
                <label className="text-xs font-medium text-(--ice-3)">موبایل ضامن تاییدیه</label>
                <input
                  className="px-3 py-2 border rounded text-sm"
                  value={form.guarantorMobile}
                  onChange={(e) => update("guarantorMobile", e.target.value)}
                  placeholder="۰۹۱۲۳۴۵۶۷۸۹"
                />
              </div>
            </div>
          </div>

                    {customerMode === "existing" && lookupCustomer && (
            <div className="mt-4 rounded-(--r) border border-(--mint)/30 bg-(--mint)/8 p-4">
              <div className="mb-2 flex items-center justify-between gap-2">
                <div className="text-[13.5px] font-bold text-(--ice)">{lookupCustomer.fullName}</div>
                <div
                  className={
                    lookupCustomer.isProfileComplete
                      ? "text-[11.5px] font-semibold text-(--mint)"
                      : "text-[11.5px] font-semibold text-(--ember)"
                  }
                >
                  {lookupCustomer.isProfileComplete ? "پروفایل کامل" : "پروفایل ناقص"}
                </div>
              </div>
              <div className="grid grid-cols-2 gap-x-4 gap-y-1 text-[12.5px] text-(--ice-2)">
                {lookupCustomer.kind === "ForeignPassportOnly" ? (
                  <div>
                    پاسپورت: <b className="tabular-nums text-(--ice)" dir="ltr">{lookupCustomer.passportNumber}</b>
                  </div>
                ) : (
                  <div>
                    کد ملی: <b className="tabular-nums text-(--ice)" dir="ltr">{fa(lookupCustomer.nationalId ?? "")}</b>
                  </div>
                )}
                <div>
                  موبایل: <span className="tabular-nums text-(--ice)">{lookupCustomer.mobile ? fa(lookupCustomer.mobile) : "—"}</span>
                </div>
                {lookupCustomer.kind !== "Iranian" && (
                  <div className="col-span-2 text-[11.5px] text-(--amber)">
                    {lookupCustomer.kind === "ForeignPassportOnly"
                      ? "اتباع بدون کد ملی — استعلام اعتباری خارجی برای او اعمال نمی‌شود؛ ارزیابی بر اساس سوابق داخلی انجام می‌شود."
                      : "اتباع دارای کد ملی (سری ۹۹۶) — استعلام اعتباری با همین کد انجام می‌شود."}
                  </div>
                )}
                <div className="col-span-2">آدرس: {lookupCustomer.address ?? "—"}</div>
                <div className="col-span-2">
                  <CustomerRiskWizardSummary customerId={lookupCustomer.id} isInstallment={paymentType === "installment"} />
                </div>
                <div className="col-span-2 text-(--ice-3)">این مشتری {fa(lookupPolicyCount)} بیمه‌نامه در سیستم دارد.</div>
              </div>
              {creditStatus?.report && creditStatus.isReusableForIssuance ? (
                <div className="mt-2 rounded-(--r) border border-(--mint)/30 bg-(--mint)/10 px-2.5 py-1.5 text-[11.5px] leading-relaxed text-(--mint)">
                  گزارش اعتباری معتبر تا {toJalaliDateTimeDisplay(creditStatus.validUntilUtc!)} موجود است — در مرحلهٔ
                  اعتبارسنجی بدون کارمزد و استعلام مجدد بازیافت می‌شود.
                </div>
              ) : creditStatus ? (
                <div className="mt-2 rounded-(--r) border border-(--edge-2) bg-(--fld) px-2.5 py-1.5 text-[11.5px] leading-relaxed text-(--ice-3)">
                  گزارش اعتباری تازه‌ای (۳۰ روز) برای این مشتری نیست — در صدور اقساطی، پرداخت کارمزد و استعلام لازم
                  می‌شود. برای اعتبارسنجی قبل از صدور، از پروندهٔ مشتری لینک پورتال بفرستید.
                </div>
              ) : null}
              {linkSentMobile && (
                <div className="mt-2 rounded-(--r) border border-(--mint)/30 bg-(--mint)/10 px-2.5 py-1.5 text-[11.5px] leading-relaxed text-(--mint)">
                  لینک اعتبارسنجی برای <b className="tabular-nums">{fa(linkSentMobile)}</b> پیامک شد — پس از پرداخت
                  کارمزد توسط مشتری و اجرای استعلام، گزارش در مرحلهٔ اعتبارسنجی بدون کارمزد مجدد بازیافت می‌شود.
                </div>
              )}
              <div className="mt-3 flex gap-2">
                <button type="button" onClick={goFromCustomerToPolicy} className={BTN_PRIMARY}>
                  ادامه با این مشتری
                </button>
                <button type="button" onClick={backToLookup} className={BTN_SECONDARY}>
                  جستجوی مجدد
                </button>
              </div>
            </div>
          )}

          {customerMode === "new" && (
            <div className="mt-4 rounded-(--r) border border-(--edge-2) bg-(--fld) p-4">
              <div className="mb-3 text-[12.5px] font-semibold text-(--ice)">
                مشتری با این شناسه پیدا نشد — اطلاعات بیمه‌گذار جدید را وارد کنید:
              </div>
              <div className="mb-3 text-[11.5px] leading-relaxed text-(--ice-3)">
                برای اعتبارسنجی قبل از صدور، «ثبت مشتری و ارسال لینک اعتبارسنجی» را بزنید (مشتری همان‌جا ثبت و لینک
                پیامک می‌شود)؛ در غیر این صورت مشتری هنگام ثبت بیمه‌نامه ساخته می‌شود.
              </div>
              {/* Foreign nationals (owner decision 2026-09-21): the selector presets itself from
                  the lookup classification, but stays switchable — e.g. a 996-typed input can be
                  re-registered as passport-only if the resident has no 996 ID after all. */}
              <div className="mb-3.5">
                <span className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">نوع هویت</span>
                <IdentityKindPicker
                  compact
                  value={form.customerKind}
                  onChange={(kind) => {
                    setForm((prev) => ({ ...prev, customerKind: kind }));
                    setDirty(tabKey, true);
                  }}
                />
              </div>
              {networkNationalId !== null && (
                <div className="mb-3 rounded-(--r) border border-(--edge-2) bg-(--card) p-3">
                  <div className="mb-2 text-[12px] font-bold text-(--ice)">سابقهٔ شبکه‌ای این مشتری</div>
                  {networkLookup.isPending ? (
                    <div className="text-[11.5px] text-(--ice-3)">در حال استعلام از شبکهٔ نمایندگی‌ها…</div>
                  ) : networkLookup.isError || !networkLookup.data || !networkLookup.data.isEnabled ? (
                    <div className="text-[11.5px] text-(--ice-3)">
                      {networkLookup.data && !networkLookup.data.isEnabled
                        ? "استعلام شبکه‌ای فعلاً فعال نیست."
                        : "استعلام شبکه‌ای در دسترس نیست."}
                    </div>
                  ) : networkLookup.data.results.length === 0 ? (
                    <div className="text-[11.5px] text-(--ice-3)">
                      سابقه‌ای برای این کد ملی در شبکهٔ نمایندگی‌ها ثبت نشده است.
                    </div>
                  ) : (
                    <NetworkRiskWizardSummary results={networkLookup.data.results} />
                  )}
                </div>
              )}
              <div className="grid grid-cols-2 gap-3.5">
                <Field label="نام" required value={form.customerFirstName} onChange={(v) => update("customerFirstName", v)} />
                <Field label="نام خانوادگی" required value={form.customerLastName} onChange={(v) => update("customerLastName", v)} />
                {form.customerKind === "ForeignPassportOnly" ? (
                  <>
                    <Field
                      label="شمارهٔ پاسپورت"
                      required
                      value={form.customerPassportNumber}
                      onChange={(v) => update("customerPassportNumber", toLatinDigits(v).toUpperCase().replace(/[^A-Z0-9]/g, "").slice(0, 15))}
                    />
                    <Field label="انقضای پاسپورت (اختیاری)" value={form.customerPassportExpiry} onChange={(v) => update("customerPassportExpiry", v)} placeholder="—" />
                  </>
                ) : (
                  <Field
                    label={form.customerKind === "ForeignResident" ? "کد ملی اتباع (سری ۹۹۶)" : "کد ملی"}
                    required
                    value={form.customerNationalId}
                    onChange={(v) => update("customerNationalId", toLatinDigits(v).replace(/\D/g, "").slice(0, 10))}
                  />
                )}
                <Field label="شمارهٔ همراه" required value={form.customerMobile} onChange={(v) => update("customerMobile", v)} placeholder="۰۹۱۲۳۴۵۶۷۸۹" />
              </div>
              {/* AGENTS.md §1.2 — optional identity details stay folded away; the wizard still
                  validates them exactly as before when the agent does fill them in. */}
              <CollapsibleSection
                className="mt-3.5"
                title="اطلاعات تکمیلی مشتری (اختیاری)"
                description="همراه اضطراری، کد پستی و آدرس — برای پرونده و پیگیری تماس، نه برای صدور بیمه‌نامه."
                defaultOpen={Boolean(form.customerEmergencyMobile || form.customerPostalCode || form.customerAddress)}
              >
                <div className="grid grid-cols-2 gap-3.5">
                  <Field label="شمارهٔ همراه اضطراری" value={form.customerEmergencyMobile} onChange={(v) => update("customerEmergencyMobile", v)} placeholder="اختیاری" />
                  <Field label="کد پستی" value={form.customerPostalCode} onChange={(v) => update("customerPostalCode", v)} placeholder="۱۲۳۴۵۶۷۸۹۰" />
                  <div className="col-span-2">
                    <Field label="آدرس" value={form.customerAddress} onChange={(v) => update("customerAddress", v)} />
                  </div>
                </div>
              </CollapsibleSection>
              <div className="mt-3 flex flex-wrap gap-2">
                <button type="button" onClick={goFromCustomerToPolicy} className={BTN_PRIMARY}>
                  ادامه
                </button>
                <button
                  type="button"
                  onClick={registerAndSendVerificationLink}
                  disabled={registering}
                  className={BTN_SECONDARY}
                >
                  {registering ? "در حال ثبت..." : "ثبت مشتری و ارسال لینک اعتبارسنجی"}
                </button>
                <button type="button" onClick={backToLookup} className={BTN_SECONDARY}>
                  جستجوی مجدد
                </button>
              </div>
            </div>
          )}
        </div>
      )}

      {step === 2 && (
        <div className="rounded-(--r-lg) border border-(--edge) bg-(--pane) p-5">
          <div className="mb-3 text-[13.5px] font-bold text-(--ice)">مشخصات بیمه‌نامه</div>
          {customerMode === "existing" && lookupCustomer && (
            <div className="mb-3.5 rounded-(--r) border border-(--mint)/30 bg-(--mint)/8 px-3 py-2 text-[12.5px] text-(--ice-2)">
              بیمه‌گذار: <b className="text-(--ice)">{lookupCustomer.fullName}</b> — کد ملی{" "}
              <b className="tabular-nums text-(--ice)" dir="ltr">{fa(lookupCustomer.nationalId ?? "")}</b>
            </div>
          )}
          <div className="grid grid-cols-2 gap-3.5">
            <div>
              <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">
                نوع بیمه‌نامه
                <RequiredMark />
              </label>
              <select
                value={form.insuranceLineId}
                onChange={(e) => {
                  // Rate is per line — a marketer picked for another line must be re-picked.
                  setMarketerId("");
                  update("insuranceLineId", e.target.value);
                }}
                className={INPUT_CLASS}
              >
                <option value="">انتخاب کنید...</option>
                {lines?.map((l) => (
                  <option key={l.id} value={l.id}>
                    {l.nameFa}
                  </option>
                ))}
              </select>
            </div>
            <PolicyNumberField
              disabled={!form.insuranceLineId || !form.issueDate}
              loading={suggestionLoading}
              suggestion={suggestion}
              lineCode={lineCode}
              onLineCodeChange={(v) => {
                setLineCode(v);
                setDirty(tabKey, true);
              }}
              serialInput={serialInput}
              onSerialChange={(v) => {
                setSerialInput(toLatinDigits(v).replace(/\D/g, ""));
                setDirty(tabKey, true);
              }}
              composedNumber={composedNumber}
              manualEntry={manualEntry}
              onToggleManual={(v) => {
                setManualEntry(v);
                setDirty(tabKey, true);
              }}
              manualNumberInput={manualNumberInput}
              onManualNumberChange={(v) => {
                setManualNumberInput(v);
                setDirty(tabKey, true);
              }}
            />

            <div>
              <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">حق بیمهٔ خالص (تومان)</label>
              <MoneyInput value={form.netPremium} onChange={(v) => update("netPremium", v)} placeholder="۸٬۱۰۰٬۰۰۰" />
              <p className="mt-1 text-[11px] text-(--ice-3)">بدون عوارض قانونی — عوارض را در فیلد بعدی وارد کنید. پایهٔ پورسانت بازاریاب همین مبلغ است.</p>
            </div>
            <div>
              <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">عوارض قانونی (تومان، اختیاری)</label>
              <MoneyInput value={form.levies} onChange={(v) => update("levies", v)} placeholder="۹۰۰٬۰۰۰" />
              <p className="mt-1 text-[11px] text-(--ice-3)">در مبلغ کل دریافتی و پرداخت به بیمه‌گر هست، ولی در پورسانت بازاریاب نه.</p>
            </div>
            <div>
              <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">کارمزد خدمات (تومان)</label>
              <MoneyInput value={form.serviceFee} onChange={(v) => update("serviceFee", v)} placeholder="۵۰۰٬۰۰۰" />
            </div>

            <div>
              <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">بیمه‌گر (اختیاری)</label>
              <input
                value={form.insurerName}
                onChange={(e) => update("insurerName", e.target.value)}
                placeholder="مثلاً بیمهٔ آسیا — خالی یعنی بیمه‌گر پیش‌فرض نمایندگی"
                className={INPUT_CLASS}
              />
            </div>

            <div className="col-span-full">
              <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">نوع پرداخت</label>
              <div className="flex flex-wrap gap-2">
                {(
                  [
                    ["installment", "اقساطی"],
                    ["cash", "نقدی"],
                  ] as [PaymentType, string][]
                ).map(([value, label]) => (
                  <button
                    key={value}
                    type="button"
                    onClick={() => {
                      setPaymentType(value);
                      setDirty(tabKey, true);
                    }}
                    className={
                      paymentType === value
                        ? "rounded-(--r) border border-(--mint) bg-(--mint)/15 px-4 py-2 text-[12.5px] font-semibold text-(--mint)"
                        : "rounded-(--r) border border-(--edge-2) bg-(--btn-bg) px-4 py-2 text-[12.5px] font-semibold text-(--ice-2) transition-colors hover:text-(--ice)"
                    }
                  >
                    {label}
                  </button>
                ))}
              </div>
              <div className="mt-1.5 text-[11.5px] leading-relaxed text-(--ice-3)">
                {paymentType === "cash"
                  ? "پرداخت کامل مبلغ در یک مرحله — بدون اقساط و بدون اعتبارسنجی."
                  : "پیشپرداخت و اقساط — مشتری از طریق لینک پورتال کارمزد استعلام را پرداخت می‌کند، استعلام اعتباری انجام می‌شود و پس از تأیید شما و تأیید قرارداد توسط مشتری، پیشپرداخت قابل دریافت است."}
              </div>
            </div>



            <div className="col-span-full">
              <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">
                بازاریاب معرف (اختیاری)
              </label>
              <select
                value={marketerId}
                onChange={(e) => {
                  setMarketerId(e.target.value);
                  setDirty(tabKey, true);
                }}
                disabled={marketerOptions === null}
                className={INPUT_CLASS}
              >
                <option value="">بدون بازاریاب</option>
                {marketerOptions?.map((m) => (
                  <option key={m.id} value={m.id}>
                    {m.fullName}
                    {m.ratePercent === null ? " — بدون نرخ برای این رشته" : ` — ${fa(m.ratePercent)}٪`}
                  </option>
                ))}
              </select>
              <ErrorBanner message={marketerOptionsError} className="mt-1.5 text-[11.5px]" />
              {!marketerOptionsError && !marketerId && (
                <p className="mt-1 text-[11px] text-(--ice-3)">
                  برای محاسبهٔ خودکار پورسانت، بازاریابِ معرف را انتخاب کنید؛ بدون بازاریاب هیچ سهم
                  پورسانتی ساخته نمی‌شود.
                </p>
              )}
              {marketerId && selectedMarketer?.ratePercent === null && (
                <p className="mt-1 text-[11px] text-(--amber)">
                  برای این بازاریاب در این رشته نرخ پورسانت تعریف نشده است؛ تا ثبت نرخ، سهم پورسانتی
                  محاسبه نمی‌شود.
                </p>
              )}
            </div>

            <DateField label="تاریخ صدور" required value={form.issueDate} onChange={(v) => update("issueDate", v)} />
            <DateField label="تاریخ شروع" required value={form.startDate} onChange={(v) => update("startDate", v)} />
            <DateField label="تاریخ پایان" required value={form.endDate} onChange={(v) => update("endDate", v)} />

            {selectedLine?.requiresVehicle && (
              <>
                <PlateField
                  required
                  value={plate}
                  onChange={(v) => {
                    setPlate(v);
                    setDirty(tabKey, true);
                  }}
                />
                <Field label="نوع خودرو" value={form.vehicleType} onChange={(v) => update("vehicleType", v)} placeholder="مثلاً پژو ۲۰۶" />
                <Field
                  label="سال ساخت (شمسی یا میلادی)"
                  value={form.manufactureYear}
                  onChange={(v) => update("manufactureYear", toLatinDigits(v).replace(/\D/g, "").slice(0, 4))}
                  placeholder="مثلاً ۱۴۰۴ یا ۲۰۲۵"
                />
              </>
            )}
            {selectedLine?.requiresVehicle && (
              <CollapsibleSection
                className="mt-3.5"
                title="شناسه‌های تکمیلی خودرو (اختیاری)"
                description="شمارهٔ شاسی، موتور و VIN — معمولاً از برگهٔ بیمه‌نامه یا کارت خودرو؛ برای صدور اجباری نیستند."
                defaultOpen={Boolean(form.chassis || form.engineNumber || form.vin)}
              >
                <div className="grid grid-cols-2 gap-3.5">
                  <Field label="شماره شاسی" value={form.chassis} onChange={(v) => update("chassis", v)} />
                  <Field label="شماره موتور" value={form.engineNumber} onChange={(v) => update("engineNumber", v)} />
                  <Field label="شماره VIN" value={form.vin} onChange={(v) => update("vin", v)} />
                </div>
              </CollapsibleSection>
            )}
            {selectedLine?.requiresProperty && (
              <>
                <Field label="نشانی محل" value={form.propertyAddress} onChange={(v) => update("propertyAddress", v)} />
                <Field label="کد پستی ملک" value={form.propertyPostalCode} onChange={(v) => update("propertyPostalCode", v)} />
              </>
            )}
            {selectedLine?.requiresOccupation && (
              <div className="relative">
                <label className="mb-1 block text-[12.5px] text-(--ice-2)">
                  شغل بیمه شده
                  <RequiredMark />
                </label>
                <input
                  value={
                    occupationOpen
                      ? occupationQuery
                      : (occupations?.find((o) => o.id === form.occupationId)?.title ?? "")
                  }
                  onChange={(e) => {
                    setOccupationQuery(e.target.value);
                    setOccupationOpen(true);
                    update("occupationId", "");
                  }}
                  onFocus={() => {
                    setOccupationQuery("");
                    setOccupationOpen(true);
                  }}
                  onBlur={() => setTimeout(() => setOccupationOpen(false), 120)}
                  placeholder="جستجوی شغل…"
                  className={INPUT_CLASS}
                />
                {occupationOpen && (
                  <div className="absolute z-10 mt-1 max-h-56 w-full overflow-auto rounded-(--r) border border-(--edge-2) bg-(--pane) shadow-lg">
                    {(occupations ?? [])
                      .filter((o) => o.title.includes(occupationQuery))
                      .map((o) => (
                        <button
                          key={o.id}
                          type="button"
                          onMouseDown={(e) => {
                            e.preventDefault();
                            update("occupationId", o.id);
                            setOccupationQuery(o.title);
                            setOccupationOpen(false);
                          }}
                          className="block w-full px-3 py-1.5 text-right text-[12.5px] text-(--ice-2) hover:bg-(--fld)"
                        >
                          {o.title}
                        </button>
                      ))}
                    {(occupations ?? []).filter((o) => o.title.includes(occupationQuery)).length === 0 && (
                      <div className="px-3 py-1.5 text-[12px] text-(--ice-3)">موردی یافت نشد</div>
                    )}
                  </div>
                )}
              </div>
            )}
          </div>

          <div className="mt-4 flex gap-2">
            <button
              type="button"
              onClick={() => (paymentType === "cash" ? savePolicy() : setStep(3))}
              disabled={saving || created !== null || lines === null}
              className={BTN_PRIMARY}
            >
              {created !== null
                ? "بیمه‌نامه ثبت شده"
                : saving
                  ? "در حال ثبت..."
                  : paymentType === "cash"
                    ? "ثبت بیمه‌نامه و ادامه"
                    : "ادامه به پیش‌نمایش اقساط"}
            </button>
            <button type="button" onClick={() => setStep(1)} disabled={created !== null} className={BTN_SECONDARY}>
              مرحلهٔ قبل
            </button>
          </div>
        </div>
      )}

      {step === 3 && created === null && paymentType === "installment" && (
        <div className="rounded-(--r-lg) border border-(--edge) bg-(--pane) p-5">
          <div className="mb-1 text-[13.5px] font-bold text-(--ice)">
            اقساط و پیش‌پرداخت — بیمه‌نامهٔ{" "}
            <span className="tabular-nums">{finalPolicyNumber}</span>
          </div>
          <div className="mb-3.5 text-[12.5px] leading-relaxed text-(--ice-3)">
            هنوز چیزی ثبت نشده است. مبلغ کل دریافتی:{" "}
            <b className="tabular-nums text-(--ice)">{money(formTotalReceivable)}</b> تومان — تعداد اقساط و
            پیش‌پرداخت را مشخص کنید و پیش‌نمایش بگیرید (پیش‌پرداخت ۰ یعنی فقط اقساط).
          </div>

          <div className="grid grid-cols-1 items-end gap-3.5 sm:grid-cols-3">
            <div>
              <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">
                تعداد اقساط
                <RequiredMark />
              </label>
              <input
                value={installmentCount}
                onChange={(e) => {
                  setInstallmentCount(toLatinDigits(e.target.value).replace(/\D/g, "").slice(0, 3));
                  setPreview(null);
                  setDirty(tabKey, true);
                }}
                className={`${INPUT_CLASS} tabular-nums`}
              />
            </div>
            <div>
              <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">پیش‌پرداخت (تومان)</label>
              <MoneyInput
                value={downPayment}
                onChange={(v) => {
                  setDownPayment(v);
                  setDownPaymentTouched(true);
                  setPreview(null);
                  setDirty(tabKey, true);
                }}
              />
            </div>
            {preview === null ? (
              <button type="button" onClick={previewSchedule} disabled={scheduling} className={BTN_PRIMARY}>
                {scheduling ? "در حال محاسبه..." : "پیش‌نمایش اقساط"}
              </button>
            ) : (
              <button type="button" onClick={() => setPreview(null)} className={BTN_SECONDARY}>
                ویرایش مبلغ و تعداد
              </button>
            )}
          </div>

          {Number(downPayment) > 0 && (
            <div className="mt-3 flex flex-wrap items-center gap-2">
              {!deferDp ? (
                <button
                  type="button"
                  onClick={() => setDeferDp(true)}
                  className="rounded-(--r) border border-(--edge-2) bg-transparent px-3 py-1.5 text-[12px] text-(--ice-2) transition-colors hover:bg-(--hov)"
                >
                  جمع‌آوری پیش‌پرداخت بعداً
                </button>
              ) : (
                <div className="flex flex-wrap items-center gap-2">
                  <span className="text-[12px] text-(--ice-3)">تاریخ تعهد پیش‌پرداخت:</span>
                  <JalaliDateField
                    value={deferDpDate}
                    onChange={setDeferDpDate}
                    className="w-[150px]"
                  />
                  <button
                    type="button"
                    onClick={() => { setDeferDp(false); setDeferDpDate(defaultDeferredDate); }}
                    className="rounded-(--r) border border-(--ember)/40 bg-transparent px-2 py-1 text-[11.5px] text-(--ember) transition-colors hover:bg-(--ember)/10"
                  >
                    انصراف
                  </button>
                  <span className="text-[11.5px] text-(--moss)">پیش‌پرداخت در تاریخ بالا جمع‌آوری می‌شود.</span>
                </div>
              )}
            </div>
          )}

          {preview && (
            <div className="mt-4">
              {preview.exceedsMaxInstallments && (
                <div className="mb-2 flex items-start gap-1.5 rounded-(--r) border border-(--ember)/30 bg-(--ember)/10 px-3 py-2 text-[12.5px] text-(--ember)">
                  <WarningIcon size={14} weight="fill" className="mt-0.5 shrink-0" />
                  تعداد اقساط از سقف تنظیم‌شدهٔ نمایندگی بیشتر است.
                </div>
              )}
              <div className="mb-2 flex flex-wrap gap-x-4 gap-y-1 rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[12.5px] text-(--ice-2)">
                <span>
                  تعداد: <b className="tabular-nums text-(--ice)">{fa(preview.installments.length)}</b> قسط
                </span>
                <span>
                  پیش‌پرداخت: <b className="tabular-nums text-(--ice)">{money(preview.downPayment)}</b>
                </span>
                <span>
                  جمع اقساط: <b className="tabular-nums text-(--ice)">{money(preview.totalInstallments)}</b>
                </span>
                <span>
                  جمع کل:{" "}
                  <b className="tabular-nums text-(--ice)">{money(preview.downPayment + preview.totalInstallments)}</b>
                </span>
              </div>
              <div className="max-h-52 overflow-y-auto">
                <table className="w-full border-collapse text-[12.5px]">
                  <thead className="sticky top-0 bg-(--pane)">
                    <tr className="text-[11px] tracking-wider text-(--ice-3)">
                      <th className="py-1 text-start font-normal">قسط</th>
                      <th className="py-1 text-start font-normal">سررسید</th>
                      <th className="py-1 text-end font-normal">مبلغ (تومان)</th>
                    </tr>
                  </thead>
                  <tbody>
                    {preview.installments.map((i) => (
                      <tr key={i.seqNo} className="border-t border-(--edge)/50 first:border-t-0">
                        <td className="py-1 text-(--ice-3)">قسط {fa(i.seqNo)}</td>
                        <td className="py-1 text-(--ice-3)">{toJalaliDisplay(i.dueDate)}</td>
                        <td className="py-1 text-end font-semibold tabular-nums text-(--ice)">{money(i.amount)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </div>
          )}

          <div className="mt-4 flex flex-wrap items-center gap-2">
            <button type="button" onClick={() => setStep(2)} className={BTN_SECONDARY}>
              مرحلهٔ قبل
            </button>
            <button type="button" onClick={confirmSchedule} disabled={preview === null || saving} className={BTN_PRIMARY}>
              {saving ? "در حال ثبت..." : "تأیید و ثبت بیمه‌نامه"}
            </button>
            <div className="text-[11.5px] leading-relaxed text-(--ice-3)">
              با تأیید، بیمه‌نامه و اقساط با هم ثبت می‌شوند؛ بعد از آن برگشت در این صفحه نیست.
            </div>
          </div>
        </div>
      )}

      {step === 4 && created && scheduleResult && paymentType === "installment" && verificationEnabled && (
        <div className="rounded-(--r-lg) border border-(--edge) bg-(--pane) p-5">
          <div className="mb-1 text-[13.5px] font-bold text-(--ice)">
            اعتبارسنجی مشتری — بیمه‌نامهٔ <span className="tabular-nums">{created.policyNumber}</span>
          </div>
          <div className="mb-4 text-[12.5px] leading-relaxed text-(--ice-3)">
            زنجیرهٔ اعتبارسنجی: پرداخت کارمزد ← استعلام اعتباری ← تأیید شما ← تأیید قرارداد توسط مشتری ← پیشپرداخت.
            سرور هم بدون تکمیل این زنجیره، دریافت پیشپرداخت را نمی‌پذیرد.
          </div>
          <PolicyVerificationStep
            policyId={created.policyId}
            deferredDownPayment={scheduledDeferred}
            deferredDueDate={scheduledDeferredDate}
            onChainCompleted={(paidOnline) => {
              if (paidOnline) setReceived(true);
              setStep(5);
            }}
            onRejected={() => setVerificationRejected(true)}
          />
          {!verificationRejected && (
            <div className="mt-4 text-[11.5px] leading-relaxed text-(--ice-3)">
              بیمه‌نامه و اقساط ثبت شده‌اند؛ بازگشت به گام‌های قبل در این صفحه نیست.
            </div>
          )}
          {verificationRejected && (
            <div className="mt-4">
              <button type="button" onClick={reset} className={BTN_SECONDARY}>
                ثبت بیمه‌نامهٔ جدید
              </button>
            </div>
          )}
        </div>
      )}

      {step === 5 && created && (paymentType === "cash" || scheduleResult || (paymentType === "installment" && !verificationEnabled)) && (
        <div className="rounded-(--r-lg) border border-(--edge) bg-(--pane) p-5">
          <div className="mb-3 text-[13.5px] font-bold text-(--ice)">
            بررسی پرونده، {paymentType === "cash" ? "ثبت پرداخت کامل" : "دریافت پیشپرداخت"} و ثبت نهایی
          </div>

          <div className="mb-4 grid grid-cols-2 gap-x-4 gap-y-1 rounded-(--r) border border-(--edge-2) bg-(--fld) p-4 text-[12.5px] text-(--ice-2)">
            <div>شمارهٔ بیمه‌نامه: <b className="tabular-nums text-(--ice)">{created.policyNumber}</b></div>
            <div>
              بیمه‌گذار:{" "}
              <b className="text-(--ice)">
                {customerMode === "existing" ? lookupCustomer?.fullName : `${form.customerFirstName.trim()} ${form.customerLastName.trim()}`.trim()}
              </b>
            </div>
            <div>نوع: <b className="text-(--ice)">{selectedLine?.nameFa}</b></div>
            <div>
              مبلغ کل: <b className="tabular-nums text-(--ice)">{money((Number(form.netPremium) || 0) + (Number(form.levies) || 0) + (Number(form.serviceFee) || 0))}</b> تومان
            </div>
            {paymentType === "cash" ? (
              <div className="col-span-2">نوع پرداخت: <b className="text-(--ice)">نقدی — پرداخت کامل در یک مرحله</b></div>
            ) : (
              <>
                <div>پیشپرداخت: <b className="tabular-nums text-(--ice)">{money(scheduledDownPayment)}</b> تومان</div>
                <div>تعداد اقساط: <b className="tabular-nums text-(--ice)">{fa(scheduleResult!.installments.length)}</b></div>
                {scheduledDeferred && scheduledDeferredDate && (
                  <div className="col-span-2">
                    وضعیت پیشپرداخت: <b className="text-(--amber)">معوق — تاریخ تعهد{" "}
                    <span className="tabular-nums">{toJalaliDisplay(scheduledDeferredDate)}</span>
                    </b>
                  </div>
                )}
              </>
            )}
          </div>

          {(paymentType === "cash" || scheduledDownPayment > 0) && (
            <div className="mb-4 border-t border-(--edge)/50 pt-3">
              {!received && paymentType === "installment" && scheduledDeferred && (
                <div className="mb-3 rounded-(--r) border border-(--amber)/40 bg-(--amber)/10 px-3 py-2 text-[12.5px] leading-relaxed text-(--amber)">
                  پیش‌پرداخت <b>معوق</b> شد — تاریخ تعهد:{" "}
                  <b className="tabular-nums">{toJalaliDisplay(scheduledDeferredDate!)}</b>. ثبت نهایی
                  اکنون بدون دریافت مجاز است؛ این تاریخ در صفحهٔ «امروز» برای پیگیری نشان داده می‌شود.
                  اگر زودتر دریافت شد، با فرم زیر ثبتش کنید.
                </div>
              )}
              {received ? (
                <>
                  <div className="text-[12.5px] font-semibold text-(--mint)">
                    {paymentType === "cash" ? "پرداخت کامل با موفقیت ثبت شد." : "پیشپرداخت با موفقیت دریافت و ثبت شد."}
                  </div>
                  {paymentType === "installment" && (
                    <div className="mt-3 text-[12.5px] text-(--moss)">
                      پیشپرداخت با موفقیت دریافت و ثبت شد.
                    </div>
                  )}
                </>
              ) : (
                <>
                  <div className="mb-2 text-[12.5px] font-semibold text-(--ice)">
                    {paymentType === "cash"
                      ? `ثبت پرداخت کامل — ${money((Number(form.netPremium) || 0) + (Number(form.levies) || 0) + (Number(form.serviceFee) || 0))} تومان`
                      : `دریافت پیشپرداخت — ${money(scheduledDownPayment)} تومان`}
                  </div>
                  <div className="mb-2 grid grid-cols-2 gap-2">
                    <div>
                      <label className="mb-1 block text-[11.5px] tracking-wider text-(--ice-3)">تاریخ دریافت</label>
                      <JalaliDateField value={receivePaidOn} onChange={setReceivePaidOn} />
                    </div>
                    <div>
                      <label className="mb-1 block text-[11.5px] tracking-wider text-(--ice-3)">روش دریافت</label>
                      <select
                        value={receiveMethodType}
                        onChange={(e) => setReceiveMethodType(e.target.value as MethodType)}
                        className={INPUT_CLASS}
                      >
                        <option value="Cash">نقدی</option>
                        <option value="BankTransfer">واریز بانکی</option>
                        <option value="Cheque">چک</option>
                        <option value="PosDirect">پوز مستقیم بیمه‌گر</option>
                      </select>
                    </div>
                  </div>
                  <div className="mb-2 grid grid-cols-2 gap-2">
                    {receiveMethodType === "BankTransfer" && (
                      <div>
                        <label className="mb-1 block text-[11.5px] tracking-wider text-(--ice-3)">
                          حساب بانکی
                          <RequiredMark />
                        </label>
                        <select value={receiveBankAccountId} onChange={(e) => setReceiveBankAccountId(e.target.value)} className={INPUT_CLASS}>
                          <option value="">انتخاب کنید...</option>
                          {bankAccounts.filter((a) => a.isActive).map((a) => (
                            <option key={a.id} value={a.id}>
                              {a.bankName} — {a.accountNumber}
                            </option>
                          ))}
                        </select>
                      </div>
                    )}
                    {(receiveMethodType === "Cash" || receiveMethodType === "Cheque") && (
                      <div>
                        <label className="mb-1 block text-[11.5px] tracking-wider text-(--ice-3)">
                          صندوق {receiveMethodType === "Cheque" && "(محل نگهداری چک)"}
                          <RequiredMark />
                        </label>
                        <select value={receiveCashBoxId} onChange={(e) => setReceiveCashBoxId(e.target.value)} className={INPUT_CLASS}>
                          <option value="">انتخاب کنید...</option>
                          {cashBoxes.filter((b) => b.isActive).map((b) => (
                            <option key={b.id} value={b.id}>
                              {b.name}
                            </option>
                          ))}
                        </select>
                      </div>
                    )}
                    <div>
                      <label className="mb-1 block text-[11.5px] tracking-wider text-(--ice-3)">شمارهٔ پیگیری / مرجع</label>
                      <input value={receiveReferenceNo} onChange={(e) => setReceiveReferenceNo(e.target.value)} className={INPUT_CLASS} />
                    </div>
                  </div>
                  {receiveMethodType === "Cheque" && (
                    <div className="mb-2 grid grid-cols-4 gap-2">
                      <Field label="شماره چک" required value={chequeNumber} onChange={setChequeNumber} />
                      <Field label="بانک عامل" required value={chequeBankName} onChange={setChequeBankName} />
                      <Field label="نام تحویل‌دهنده" value={chequePresenterName} onChange={setChequePresenterName} />
                      <div>
                        <label className="mb-1 block text-[11.5px] tracking-wider text-(--ice-3)">سرسید چک</label>
                        <JalaliDateField value={chequeDueDate} onChange={setChequeDueDate} />
                      </div>
                    </div>
                  )}
                  <button
                    type="button"
                    onClick={paymentType === "cash" ? recordFullPayment : receiveDownPayment}
                    disabled={receiving}
                    className={BTN_PRIMARY}
                  >
                    {receiving ? "در حال ثبت..." : "ثبت دریافت"}
                  </button>
                </>
              )}
            </div>
          )}
          {paymentType === "installment" && scheduledDownPayment <= 0 && (
            <div className="mb-4 rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[12.5px] leading-relaxed text-(--ice-3)">
              برای این بیمه‌نامه پیشپرداخت تعریف نشده — پس از مرور پرونده در بالا می‌توانید ثبت نهایی کنید.
            </div>
          )}

          <div className="flex gap-2">
            <button
              type="button"
              onClick={finalize}
              disabled={!canFinalize}
              title={canFinalize ? undefined : "ابتدا دریافت را ثبت کنید"}
              className={BTN_PRIMARY}
            >
              ثبت نهایی
            </button>
            <button
              type="button"
              onClick={() => setStep(paymentType === "cash" ? 4 : 3)}
              disabled={created !== null}
              className={BTN_SECONDARY}
            >
              مرحلهٔ قبل
            </button>
          </div>
          {((paymentType === "cash" && !received) ||
            (paymentType === "installment" && scheduledDownPayment > 0 && !received && !scheduledDeferred)) && (
            <div className="mt-2 text-[11.5px] text-(--ice-3)">
              «ثبت نهایی» پس از ثبت {paymentType === "cash" ? "پرداخت کامل" : "دریافت پیشپرداخت"} فعال می‌شود.
            </div>
          )}
        </div>
      )}

      {finalized && created && (
        <div className="mt-4.5 rounded-(--r-lg) border border-(--mint)/30 bg-(--mint)/8 p-5">
          <div className="mb-3 text-[14px] font-bold text-(--mint)">بیمه‌نامه با موفقیت ثبت و نهایی شد</div>
          <div className="mb-4 text-[13.5px] text-(--ice-2)">
            شمارهٔ بیمه‌نامه: <b>{created.policyNumber}</b> — پروندهٔ بیمه‌نامه در تب جدید باز شد.
          </div>
          <div className="flex gap-2">
            <button type="button" onClick={openPolicyFile} className={BTN_PRIMARY}>
              مشاهدهٔ پروندهٔ بیمه‌نامه
            </button>
            <button type="button" onClick={reset} className={BTN_SECONDARY}>
              ثبت بیمه‌نامهٔ جدید
            </button>
          </div>
        </div>
      )}

      {gapPrompt && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/40 p-4">
          <div className="w-full max-w-sm rounded-(--r-lg) border border-(--ember)/30 bg-(--pane) p-5 shadow-xl">
            <div className="mb-2 flex items-center gap-1.5 text-[14px] font-bold text-(--ember)">
              <WarningIcon size={16} weight="fill" className="shrink-0" />
              {fa(gapPrompt.length)} شماره جا افتاده
            </div>
            <div className="mb-4 text-[13.5px] tabular-nums text-(--ice-2)" dir="ltr">
              {gapPrompt.map(fa).join(" و ")}
            </div>
            <div className="mb-4 text-[12.5px] leading-relaxed text-(--ice-3)">
              اگر عمدی است ادامه دهید. معمولاً این یعنی بیمه‌نامهای در فناوران هست که هنوز در سیستم ثبت نشده.
            </div>
            <div className="flex gap-2">
              <button
                type="button"
                onClick={() => {
                  setGapConfirmed(true);
                  setGapPrompt(null);
                }}
                className="rounded-(--r) border border-(--ember) bg-(--ember) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105"
              >
                ادامه
              </button>
              <button type="button" onClick={() => setGapPrompt(null)} className={BTN_SECONDARY}>
                اصلاح
              </button>
            </div>
          </div>
        </div>
      )}

      {mismatchPrompt && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/40 p-4">
          <div className="w-full max-w-sm rounded-(--r-lg) border border-(--ember)/30 bg-(--pane) p-5 shadow-xl">
            <div className="mb-2 flex items-center gap-1.5 text-[14px] font-bold text-(--ember)">
              <WarningIcon size={16} weight="fill" className="shrink-0" />
              عدم تطابق در شمارهٔ واردشده
            </div>
            <ul className="mb-4 list-inside list-disc space-y-1 text-[12.5px] leading-relaxed text-(--ice-2)">
              {mismatchPrompt.map((w, i) => (
                <li key={i}>{w}</li>
              ))}
            </ul>
            <div className="mb-4 text-[12.5px] leading-relaxed text-(--ice-3)">
              موارد مرزی واقعی وجود دارد — صدور آخر اسفند، انتقال پرونده. اگر عمدی است ادامه دهید.
            </div>
            <div className="flex gap-2">
              <button
                type="button"
                onClick={() => {
                  setNumberWarningsConfirmed(true);
                  setMismatchPrompt(null);
                }}
                className="rounded-(--r) border border-(--ember) bg-(--ember) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105"
              >
                ادامه
              </button>
              <button type="button" onClick={() => setMismatchPrompt(null)} className={BTN_SECONDARY}>
                اصلاح
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}

function Field({
  label,
  value,
  onChange,
  placeholder,
  required = false,
}: {
  label: string;
  value: string;
  onChange: (v: string) => void;
  placeholder?: string;
  required?: boolean;
}) {
  return (
    <div>
      <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">
        {label}
        {required && <RequiredMark />}
      </label>
      <input value={value} onChange={(e) => onChange(e.target.value)} placeholder={placeholder} className={INPUT_CLASS} />
    </div>
  );
}

function DateField({
  label,
  value,
  onChange,
  readOnly = false,
  required = false,
}: {
  label: string;
  value: string;
  onChange: (v: string) => void;
  readOnly?: boolean;
  required?: boolean;
}) {
  return (
    <div>
      <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">
        {label}
        {required && <RequiredMark />}
      </label>
      <JalaliDateField value={value} onChange={onChange} readOnly={readOnly} />
    </div>
  );
}
