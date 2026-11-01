import { useCallback, useEffect, useState } from "react";
import { api, ApiError } from "../../lib/api";
import { fa, money } from "../../lib/persian";
import { toJalaliDateTimeDisplay, toJalaliDisplay, todayIsoLocal } from "../../lib/jalali";
import { CreditReportCard, type CreditReportDto } from "../../components/CreditReportCard";
import { WaiverNotice } from "../../components/WaiverNotice";
import { JalaliDateField } from "../../components/JalaliDateField";

/// Wizard step 3.5 (owner decision 2026-09-01, funding reworked by 2026-10-13 change 1) — the
/// operator side of the issuance-verification chain: starting it fires the api.ir credit inquiries
/// immediately, funded by the agency's pre-bought verification credits — the customer never pays
/// an inquiry fee through the platform. Watch the stage, read the credit report, approve or reject
/// (reject cancels the policy), then hand off to the down-payment step. Later stages advance on
/// the customer's phone, so the view polls until it reaches a terminal stage or one that needs an
/// operator decision. When the customer already has a fresh report (≤30 days, standalone or from a
/// previous policy — owner decision 2026-09-03), starting the chain reuses it: the stage begins at
/// ReportReady with no new inquiry and no credit spent.
interface PolicyVerificationDto {
  invitationId: string | null;
  token: string | null;
  stage: string | null;
  status: string | null;
  expiresAtUtc: string | null;
  inquiryFeeToman: number | null;
  downPaymentAmountToman: number | null;
  agencyDecisionAtUtc: string | null;
  customerApprovedAtUtc: string | null;
  downPaymentPaidAtUtc: string | null;
  creditReport: CreditReportDto | null;
  smsSent: boolean | null;
  externalInquiryNotApplicable: boolean;
  externalInquiryNotApplicableReason: string | null;
  reusedPreviousReport: boolean;
}

const STAGE_LABELS: Record<string, string> = {
  // FeePending survives only on legacy links minted before owner decision 2026-10-13 change 1 —
  // new chains never wait on a customer payment; the credit funds the inquiry directly.
  FeePending: "در انتظار پرداخت کارمزد استعلام توسط مشتری",
  FeePaid: "استعلام انجام نشد — قابل تلاش مجدد",
  ReportReady: "گزارش اعتباری آماده است — تصمیم شما لازم است",
  AgencyApproved: "تأیید شد — در انتظار تأیید قرارداد توسط مشتری",
  CustomerApproved: "مشتری قرارداد را تأیید کرد — نوبت پیشپرداخت است",
  Completed: "زنجیرهٔ اعتبارسنجی کامل شد",
  Rejected: "اعتبارسنجی رد شد — بیمه‌نامه لغو شد",
};

const POLL_MS = 4000;

export function PolicyVerificationStep({
  policyId,
  onChainCompleted,
  onRejected,
}: {
  policyId: string;
  /** paidOnline=false → the operator will record the down payment manually in the next step. */
  onChainCompleted: (paidOnline: boolean) => void;
  onRejected: () => void;
}) {
  const [dto, setDto] = useState<PolicyVerificationDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [copied, setCopied] = useState(false);
  const [postponePaidOn, setPostponePaidOn] = useState<string | null>(null);
  const [postponing, setPostponing] = useState(false);
  const [postponeError, setPostponeError] = useState<string | null>(null);
  const [showingPostpone, setShowingPostpone] = useState(false);
  const [confirmingReject, setConfirmingReject] = useState(false);

  const load = useCallback(async () => {
    try {
      setDto(await api.get<PolicyVerificationDto>(`/policies/${policyId}/verification`));
      setError(null);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "خطا در دریافت وضعیت اعتبارسنجی.");
    } finally {
      setLoading(false);
    }
  }, [policyId]);

  useEffect(() => {
    void load();
  }, [load]);

  // Poll while the chain is waiting on the customer (fee, contract approval, online payment) —
  // every reload re-schedules the next tick until a terminal stage stops it.
  const stage = dto?.stage ?? null;
  useEffect(() => {
    if (!stage || stage === "Completed" || stage === "Rejected") return;
    const h = setTimeout(() => void load(), POLL_MS);
    return () => clearTimeout(h);
  }, [stage, dto, load]);

  async function run(action: () => Promise<PolicyVerificationDto>) {
    setBusy(true);
    setError(null);
    try {
      setDto(await action());
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "عملیات ناموفق بود.");
    } finally {
      setBusy(false);
    }
  }

  const start = () => run(() => api.post<PolicyVerificationDto>(`/policies/${policyId}/verification`));
  const retryInquiries = () =>
    run(() => api.post<PolicyVerificationDto>(`/policies/${policyId}/verification/retry-inquiries`));
  const decide = (approve: boolean) =>
    run(() =>
      api.post<PolicyVerificationDto>(`/policies/${policyId}/verification/decision`, { approve }),
    ).then(() => {
      if (!approve) onRejected();
    });

  const handlePostpone = async () => {
    if (!postponePaidOn) return;
    setPostponing(true);
    setPostponeError(null);
    try {
      await api.post(`/policies/${policyId}/verification/down-payment/paid-on`, {
        paidOn: postponePaidOn,
      });
      setShowingPostpone(false);
      setPostponePaidOn(null);
      await load();
    } catch (err) {
      setPostponeError(
        err instanceof ApiError ? err.message : "تأجیل تاریخ پیشپرداخت ناموفق بود.",
      );
    } finally {
      setPostponing(false);
    }
  };

  function copyLink() {
    if (!dto?.token) return;
    void navigator.clipboard.writeText(`${window.location.origin}/portal/${dto.token}`);
    setCopied(true);
    setTimeout(() => setCopied(false), 2000);
  }

  if (loading) {
    return <div className="text-[13.5px] text-(--ice-3)">در حال بارگذاری وضعیت اعتبارسنجی…</div>;
  }

  return (
    <div>
      {error && (
        <div className="mb-3.5 rounded-(--r) border border-(--ember)/30 bg-(--ember)/10 px-3 py-2 text-[12.5px] leading-relaxed text-(--ember)">
          {error}
        </div>
      )}

      {/* Loading / empty / error are all distinct (rule 16): loading above, error above, and the
          "no chain yet" empty state is the start button below. */}
      {!dto?.invitationId ? (
        <div>
          <div className="mb-3 text-[12.5px] leading-relaxed text-(--ice-2)">
            برای صدور اقساطی، استعلام چک برگشتی و تسهیلات بانکی بلافاصله و با اعتبار نمایندگی به‌صورت خودکار
            اجرا میشود؛ سپس پس از بررسی شما و تأیید قرارداد توسط مشتری، پیشپرداخت قابل دریافت خواهد بود.
            مشتری هیچ کارمزدی از طریق پلتفرم پرداخت نمیکند.
          </div>
          <button type="button" onClick={start} disabled={busy} className="rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105 disabled:cursor-not-allowed disabled:opacity-50">
            {busy ? "در حال ارسال…" : "شروع اعتبارسنجی و ارسال لینک به مشتری"}
          </button>
        </div>
      ) : (
        <>
          <div className="mb-3.5 flex flex-wrap items-center gap-2">
            <div className="rounded-full border border-(--mint)/40 bg-(--mint)/10 px-3 py-1 text-[11.5px] font-semibold text-(--mint)">
              {STAGE_LABELS[dto.stage ?? ""] ?? "وضعیت نامشخص"}
            </div>
            {dto.inquiryFeeToman != null && (
              <div className="text-[11.5px] text-(--ice-3)">
                {dto.inquiryFeeToman === 0
                  ? "بدون کارمزد — از اعتبار نمایندگی"
                  : <>
                      کارمزد استعلام: <span className="tabular-nums">{money(dto.inquiryFeeToman)}</span> تومان
                    </>}
              </div>
            )}
            {dto.expiresAtUtc && (
              <div className="text-[11.5px] text-(--ice-3)">
                اعتبار لینک تا {fa(toJalaliDateTimeDisplay(dto.expiresAtUtc))}
              </div>
            )}
          </div>

          {dto.stage === "Rejected" ? (
            <div className="rounded-(--r) border border-(--ember)/30 bg-(--ember)/10 px-3 py-3 text-[12.5px] leading-relaxed text-(--ember)">
              <div className="mb-1 font-bold">اعتبارسنجی رد شد و بیمه‌نامه لغو گردید.</div>
              این تصمیم قطعی است؛ ادامهٔ زنجیره، تأیید قرارداد و دریافت پیش‌پرداخت برای این پرونده غیرفعال است.
              {dto.agencyDecisionAtUtc && (
                <div className="mt-1 text-[11.5px] text-(--ice-3)">زمان تصمیم: {fa(toJalaliDateTimeDisplay(dto.agencyDecisionAtUtc))}</div>
              )}
              <div className="mt-1">در صورت نیاز، پس از بررسی موضوع، بیمه‌نامهٔ جدیدی از طریق نمایندگی ثبت کنید.</div>
            </div>
          ) : (
            <>
              <div className="mb-3.5 flex flex-wrap items-center gap-2 rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2">
                <span className="text-[11.5px] text-(--ice-3)">لینک پورتال مشتری:</span>
                <span dir="ltr" className="truncate text-[11.5px] text-(--ice-2)">
                  {window.location.origin}/portal/{dto.token}
                </span>
                <button
                  type="button"
                  onClick={copyLink}
                  className="rounded-(--r) border border-(--edge-2) bg-(--btn-bg) px-2.5 py-1 text-[11.5px] font-semibold text-(--ice-2) transition-colors hover:text-(--ice)"
                >
                  {copied ? "کپی شد" : "کپی"}
                </button>
                {dto.smsSent === false && dto.inquiryFeeToman !== 0 && (
                  <span className="text-[11.5px] text-(--ember)">پیامک ارسال نشد — لینک را دستی به مشتری بدهید.</span>
                )}
                {dto.inquiryFeeToman === 0 && (
                  <span className="text-[11.5px] text-(--ice-3)">
                    لینک قرارداد پس از تأیید شما برای مشتری پیامک میشود.
                  </span>
                )}
              </div>

              {dto.stage === "FeePending" && (
                <div className="text-[12.5px] leading-relaxed text-(--ice-3)">
                  منتظر پرداخت کارمزد توسط مشتری… پس از پرداخت، استعلام‌های اعتباری به‌صورت خودکار اجرا میشوند و
                  گزارش همین‌جا نمایش داده میشود.
                </div>
              )}

              {dto.stage === "FeePaid" && (
                <div>
                  <div className="mb-2.5 text-[12.5px] leading-relaxed text-(--ember)">
                    استعلام اعتباری از سرویس استعلام پاسخ نداد. با «تلاش مجدد» استعلام دوباره اجرا میشود —
                    بدون هیچ پرداختی؛ فقط اعتبار نمایندگی مصرف میشود.
                  </div>
                  <button
                    type="button"
                    onClick={retryInquiries}
                    disabled={busy}
                    className="rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105 disabled:cursor-not-allowed disabled:opacity-50"
                  >
                    {busy ? "در حال تلاش…" : "تلاش مجدد استعلام"}
                  </button>
                </div>
              )}

              {dto.reusedPreviousReport && dto.creditReport && dto.stage !== "Completed" && (
                <div className="mb-3.5 rounded-(--r) border border-(--mint)/30 bg-(--mint)/10 px-3 py-2 text-[12.5px] leading-relaxed text-(--mint)">
                  استعلام قبلی مشتری ({fa(toJalaliDateTimeDisplay(dto.creditReport.retrievedAtUtc))}) بازیافت شد —
                  استعلام مجدد و مصرف اعتبار لازم نیست.
                </div>
              )}

              {/* The explicit «اعمال نشد» state (rules 15/17): a passport-only customer's chain
                  runs WITHOUT the external inquiry — this is a deliberate skip, never an empty
                  result and never an error. */}
              {dto.externalInquiryNotApplicable && !dto.creditReport && (
                <WaiverNotice className="mb-3.5" title="استعلام اعتباری خارجی: اعمال نشد.">
                  {dto.externalInquiryNotApplicableReason ??
                    "این مشتری فاقد کد ملی است و استعلام خارجی برای او اجرا نمیشود — تصمیم اعتباری بر اساس سوابق داخلی گرفته میشود."}
                </WaiverNotice>
              )}

              {dto.creditReport && <CreditReportCard report={dto.creditReport} />}

              {dto.stage === "ReportReady" && (
                <div className="flex flex-wrap gap-2">
                  <button
                    type="button"
                    onClick={() => void decide(true)}
                    disabled={busy}
                    className="rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105 disabled:cursor-not-allowed disabled:opacity-50"
                  >
                    {busy ? "…" : "تأیید و ادامه"}
                  </button>
                  {confirmingReject ? (
                    <button
                      type="button"
                      onClick={() => void decide(false)}
                      disabled={busy}
                      className="rounded-(--r) border border-(--ember) bg-(--ember) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105 disabled:cursor-not-allowed disabled:opacity-50"
                    >
                      تأیید لغو بیمه‌نامه
                    </button>
                  ) : (
                    <button
                      type="button"
                      onClick={() => setConfirmingReject(true)}
                      className="rounded-(--r) border border-(--ember)/50 bg-transparent px-4 py-2 text-[12.5px] font-semibold text-(--ember) transition-colors hover:bg-(--ember)/10"
                    >
                      رد و لغو بیمه‌نامه
                    </button>
                  )}
                  {confirmingReject && (
                    <button
                      type="button"
                      onClick={() => setConfirmingReject(false)}
                      className="rounded-(--r) border border-(--edge-2) bg-(--btn-bg) px-4 py-2 text-[12.5px] font-semibold text-(--ice-2)"
                    >
                      بازگشت
                    </button>
                  )}
                </div>
              )}

              {dto.stage === "AgencyApproved" && (
                <div className="text-[12.5px] leading-relaxed text-(--ice-3)">
                  لینک قرارداد و جدول اقساط برای مشتری پیامک شد — منتظر تأیید او…
                </div>
              )}

              {dto.stage === "CustomerApproved" && (
                <div className="flex flex-wrap items-center gap-3">
                  <button
                    type="button"
                    onClick={() => onChainCompleted(false)}
                    className="rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105"
                  >
                    دریافت پیشپرداخت بهصورت دستی
                  </button>
                  <span className="text-[11.5px] leading-relaxed text-(--ice-3)">
                    یا منتظر بمانید تا مشتری پیشپرداخت را آنلاین پرداخت کند.
                  </span>
                </div>
              )}

              {dto.stage === "Completed" && (
                <div className="flex flex-wrap items-center gap-3">
                  <div className="text-[12.5px] font-semibold text-(--mint)">
                    پیشپرداخت بهصورت آنلاین پرداخت و ثبت شد.
                  </div>
                  {dto.downPaymentPaidAtUtc && (
                    <div className="text-[12.5px] leading-relaxed text-(--ice-2)">
                      تاریخ دریافت:{" "}
                      <span className="font-semibold">{toJalaliDisplay(dto.downPaymentPaidAtUtc)}</span>
                    </div>
                  )}
                  <button
                    type="button"
                    onClick={() => setShowingPostpone(!showingPostpone)}
                    disabled={postponing}
                    className="rounded-(--r) border border-(--edge-2) bg-transparent px-4 py-2 text-[12.5px] font-semibold text-(--ice-2) transition-colors hover:bg-(--hov) disabled:cursor-not-allowed disabled:opacity-50"
                  >
                    تأجیل تاریخ دریافت
                  </button>
                  {showingPostpone && !postponing && (
                    <div className="flex items-center gap-2">
                      <JalaliDateField
                        value={postponePaidOn ?? todayIsoLocal()}
                        onChange={setPostponePaidOn}
                        className="w-[160px]"
                      />
                      <button
                        type="button"
                        onClick={handlePostpone}
                        disabled={!postponePaidOn}
                        className="rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105 disabled:cursor-not-allowed disabled:opacity-50"
                      >
                        ثبت
                      </button>
                      {postponeError && (
                        <span className="text-[11px] text-(--ember)">{postponeError}</span>
                      )}
                    </div>
                  )}
                  {postponing && <span className="text-[12px] text-(--ice-3)">در حال ثبت…</span>}
                  <button
                    type="button"
                    onClick={() => onChainCompleted(true)}
                    className="rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105"
                  >
                    ادامه
                  </button>
                </div>
              )}
            </>
          )}
        </>
      )}
    </div>
  );
}
