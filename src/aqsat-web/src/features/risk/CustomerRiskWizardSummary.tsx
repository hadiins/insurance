import { fa } from "../../lib/persian";
import { useCustomerRisk } from "./riskApi";
import { RISK_DECISION_STYLES, RISK_LEVEL_STYLES } from "./riskTypes";

/** The existing customer's latest internal risk assessment, shown in the issuance wizard. For an
 * installment sale a High/Critical level or a non-Approve decision is called out as a warning. */
export function CustomerRiskWizardSummary({ customerId, isInstallment }: { customerId: string; isInstallment: boolean }) {
  const risk = useCustomerRisk(customerId);

  if (risk.isLoading) {
    return <div className="mt-3 text-[11.5px] text-(--ice-3)">در حال بارگذاری ارزیابی ریسک…</div>;
  }
  if (risk.isError || !risk.data) {
    return <div className="mt-3 text-[11.5px] text-(--ice-3)">ارزیابی ریسک در دسترس نیست.</div>;
  }
  const latest = risk.data.latest;
  if (!risk.data.hasAssessment || !latest) {
    return (
      <div className="mt-3 text-[11.5px] text-(--ice-3)">
        {risk.data.insufficientData ? "سابقهٔ کافی برای ارزیابی ریسک این مشتری نیست." : "این مشتری هنوز ارزیابی ریسک نشده است."}
      </div>
    );
  }

  const level = RISK_LEVEL_STYLES[latest.riskLevelKey];
  const decision = RISK_DECISION_STYLES[latest.decisionKey];
  const warn = isInstallment
    && (latest.riskLevelKey === "High" || latest.riskLevelKey === "Critical" || latest.decisionKey !== "Approve");

  return (
    <div className="mt-3 border-t border-(--edge) pt-3">
      <div className="flex flex-wrap items-center gap-2 text-[12.5px] text-(--ice-2)">
        <span>امتیاز ریسک:</span>
        <b className="tabular-nums text-(--ice)">{fa(latest.score)}</b>
        <span className={level.chip}>{level.label}</span>
        <span className={decision.chip}>{decision.label}</span>
        {latest.overdueCount > 0 && <span className="text-(--ice-3)">— {fa(latest.overdueCount)} قسط معوق</span>}
        {latest.returnedChequeCount > 0 && <span className="text-(--ice-3)">— {fa(latest.returnedChequeCount)} چک برگشتی</span>}
      </div>
      {warn && (
        <div className="mt-2 rounded-(--r) border border-(--ember)/30 bg-(--ember)/10 px-3 py-2 text-[12px] text-(--ember)">
          ریسک این مشتری برای فروش قسطی بالاست ({level.label}، پیشنهاد سیستم: {decision.label}). پیش از صدور، شرایط پیشپرداخت یا ضمانت را بررسی کنید.
        </div>
      )}
    </div>
  );
}
