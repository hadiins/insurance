import { useEffect, useState } from "react";
import { api, ApiError, getActiveOrgId, getToken } from "../../lib/api";
import { fa, money } from "../../lib/persian";
import { todayIsoLocal } from "../../lib/jalali";
import { ErrorBanner, ErrorState } from "../../components/ErrorState";
import { INPUT_CLASS_SM } from "../../components/form";

interface InsuranceLineDto {
  id: string;
  nameFa: string;
}

interface MarketerDto {
  id: string;
  fullName: string;
  mobile: string;
  type: string;
  isActive: boolean;
  appUserId: string | null;
  appUserFullName: string | null;
  appUserMobile: string | null;
}

interface MarketerRateDto {
  id: string;
  insuranceLineId: string;
  insuranceLineName: string;
  ratePercent: number;
  effectiveFrom: string;
  effectiveTo: string | null;
}

interface CommissionEntryDto {
  id: string;
  policyId: string;
  policyNumber: string;
  installmentSeqNo: number | null;
  amount: number;
  status: string;
  eligibleAt: string | null;
  paidAt: string | null;
}

interface CommissionSummaryDto {
  pending: number;
  payable: number;
  paid: number;
  entries: CommissionEntryDto[];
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

const STATUS_LABEL: Record<string, string> = {
  Pending: "در انتظار تسویه",
  Payable: "قابل پرداخت",
  Paid: "پرداخت‌شده",
};

export function MarketersPage() {
  const [marketers, setMarketers] = useState<MarketerDto[] | null>(null);
  const [lines, setLines] = useState<InsuranceLineDto[] | null>(null);
  const [selected, setSelected] = useState<MarketerDto | null>(null);
  const [rates, setRates] = useState<MarketerRateDto[] | null>(null);
  const [commissions, setCommissions] = useState<CommissionSummaryDto | null>(null);
  const [cashBoxes, setCashBoxes] = useState<CashBoxDto[]>([]);
  const [bankAccounts, setBankAccounts] = useState<BankAccountDto[]>([]);
  const [error, setError] = useState<string | null>(null);

  const [payMethod, setPayMethod] = useState<"Cash" | "BankTransfer">("Cash");
  const [payCashBoxId, setPayCashBoxId] = useState("");
  const [payBankAccountId, setPayBankAccountId] = useState("");

  const [newName, setNewName] = useState("");
  const [newMobile, setNewMobile] = useState("");
  const [newRateLine, setNewRateLine] = useState("");
  const [newRatePercent, setNewRatePercent] = useState("");

  const [panelMobile, setPanelMobile] = useState("");
  const [panelName, setPanelName] = useState("");
  const [panelPassword, setPanelPassword] = useState("");

  useEffect(() => {
    setPanelMobile(selected?.mobile ?? "");
    setPanelName(selected?.fullName ?? "");
    setPanelPassword("");
    // Defaults come from the marketer record; re-defaulting on every keystroke elsewhere would
    // wipe what the manager is typing.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [selected?.id]);

  /** One place for a failed background load: the banner at the top of the page is its error state,
   * so a failed fetch can never leave a section silently empty/stale (CLAUDE.md rule 15). */
  function fail(fallback: string) {
    return (err: unknown) => setError(err instanceof ApiError ? err.message : fallback);
  }

  function reload() {
    api.get<MarketerDto[]>("/marketers").then(setMarketers).catch(fail("خطا در بارگذاری فهرست بازاریاب‌ها"));
  }

  useEffect(() => {
    reload();
    api.get<InsuranceLineDto[]>("/insurance-lines").then(setLines).catch(fail("خطا در بارگذاری رشته‌های بیمه"));
    api
      .get<CashBoxDto[]>("/settings/cash-and-bank/cash-boxes")
      .then(setCashBoxes)
      .catch(fail("خطا در بارگذاری صندوق‌ها"));
    api
      .get<BankAccountDto[]>("/settings/cash-and-bank/bank-accounts")
      .then(setBankAccounts)
      .catch(fail("خطا در بارگذاری حساب‌های بانکی"));
  }, []);

  useEffect(() => {
    if (!selected) {
      setRates(null);
      setCommissions(null);
      return;
    }
    api
      .get<MarketerRateDto[]>(`/marketers/${selected.id}/rates`)
      .then(setRates)
      .catch(fail("خطا در بارگذاری نرخ‌های پورسانت"));
    api
      .get<CommissionSummaryDto>(`/marketers/${selected.id}/commissions`)
      .then(setCommissions)
      .catch(fail("خطا در بارگذاری پورسانت‌ها"));
  }, [selected]);

  async function createMarketer() {
    if (!newName.trim() || !newMobile.trim()) {
      setError("نام و شمارهٔ همراه الزامی است.");
      return;
    }
    setError(null);
    try {
      await api.post("/marketers", { fullName: newName.trim(), mobile: newMobile.trim(), nationalId: null, type: "Independent", appUserId: null });
      setNewName("");
      setNewMobile("");
      reload();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "ثبت بازاریاب ناموفق بود.");
    }
  }

  async function addRate() {
    if (!selected || !newRateLine || !newRatePercent) {
      setError("رشتهٔ بیمه و درصد پورسانت را انتخاب کنید.");
      return;
    }
    setError(null);
    try {
      await api.post(`/marketers/${selected.id}/rates`, {
        insuranceLineId: newRateLine,
        ratePercent: Number(newRatePercent),
        effectiveFrom: todayIsoLocal(),
      });
      setNewRatePercent("");
      api
        .get<MarketerRateDto[]>(`/marketers/${selected.id}/rates`)
        .then(setRates)
        .catch(fail("خطا در بارگذاری نرخ‌های پورسانت"));
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "ثبت نرخ ناموفق بود.");
    }
  }

  async function grantPanelAccess() {
    if (!selected || !panelMobile.trim()) {
      setError("شمارهٔ همراه حساب پنل الزامی است.");
      return;
    }
    setError(null);
    try {
      const updated = await api.post<MarketerDto>(`/marketers/${selected.id}/panel-access`, {
        mobile: panelMobile.trim(),
        password: panelPassword || null,
        fullName: panelName.trim() || null,
      });
      setSelected(updated);
      reload();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "ایجاد دسترسی پنل ناموفق بود.");
    }
  }

  async function revokePanelAccess() {
    if (!selected) return;
    setError(null);
    try {
      const updated = await api.delete<MarketerDto>(`/marketers/${selected.id}/panel-access`);
      setSelected(updated);
      reload();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "قطع دسترسی پنل ناموفق بود.");
    }
  }

  /** Monthly statement: "" = full history, otherwise a Jalali "YYYY/MM" picked below. */
  const [statementMonth, setStatementMonth] = useState("");
  const recentJalaliMonths = (() => {
    const parts = new Intl.DateTimeFormat("en-US-u-ca-persian", { year: "numeric", month: "numeric", timeZone: "Asia/Tehran" }).formatToParts(new Date());
    let y = Number(parts.find((p) => p.type === "year")?.value);
    let m = Number(parts.find((p) => p.type === "month")?.value);
    const out: string[] = [];
    for (let i = 0; i < 12; i++) {
      out.push(`${y}/${String(m).padStart(2, "0")}`);
      m -= 1;
      if (m === 0) { m = 12; y -= 1; }
    }
    return out;
  })();

  async function exportCommissions() {
    if (!selected) return;
    const headers = new Headers();
    const token = getToken();
    const orgId = getActiveOrgId();
    if (token) headers.set("Authorization", `Bearer ${token}`);
    if (orgId) headers.set("X-Organization-Id", orgId);
    const [sy, sm] = statementMonth ? statementMonth.split("/") : [];
    const q = statementMonth ? `?year=${Number(sy)}&month=${Number(sm)}` : "";
    const response = await fetch(`/api/marketers/${selected.id}/commissions/export${q}`, { headers });
    if (!response.ok) {
      setError("دریافت صورتحساب کمیسیون ناموفق بود.");
      return;
    }
    const url = URL.createObjectURL(await response.blob());
    const link = document.createElement("a");
    link.href = url;
    link.download = `commissions-${selected.id.slice(0, 8)}.xlsx`;
    link.click();
    URL.revokeObjectURL(url);
  }

  async function payCommissions() {
    if (!selected || !commissions) return;
    const payableIds = commissions.entries.filter((e) => e.status === "Payable").map((e) => e.id);
    if (payableIds.length === 0) return;
    if (payMethod === "Cash" && !payCashBoxId) {
      setError("برای پرداخت نقدی، انتخاب صندوق الزامی است.");
      return;
    }
    if (payMethod === "BankTransfer" && !payBankAccountId) {
      setError("برای واریز بانکی، انتخاب حساب بانکی الزامی است.");
      return;
    }
    setError(null);
    try {
      await api.post(`/marketers/${selected.id}/commissions/pay`, {
        commissionEntryIds: payableIds,
        methodType: payMethod,
        cashBoxId: payMethod === "Cash" ? payCashBoxId : null,
        bankAccountId: payMethod === "BankTransfer" ? payBankAccountId : null,
      });
      api
        .get<CommissionSummaryDto>(`/marketers/${selected.id}/commissions`)
        .then(setCommissions)
        .catch(fail("خطا در بارگذاری پورسانت‌ها"));
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "پرداخت پورسانت ناموفق بود.");
    }
  }

  return (
    <div>
      <h2 className="mb-1 text-xl font-extrabold tracking-tight text-(--ice)">
        بازاریاب‌ها <em className="font-extralight not-italic text-(--ice-2)">و پورسانت</em>
      </h2>
      <div className="mb-4.5 text-[12.5px] text-(--ice-3)">هر بازاریاب برای هر رشتهٔ بیمه یک نرخ پورسانت جداگانه دارد</div>

      <ErrorBanner message={error} className="mb-4.5 text-[12.5px]" />

      <div className="mb-4.5 grid grid-cols-1 gap-4 xl:grid-cols-[minmax(260px,1fr)_minmax(0,2fr)]">
        <div className="rounded-(--r-lg) border border-(--edge) bg-(--pane) p-4">
          <div className="mb-3 flex gap-2">
            <input
              value={newName}
              onChange={(e) => setNewName(e.target.value)}
              placeholder="نام بازاریاب *"
              className={INPUT_CLASS_SM}
            />
          </div>
          <div className="mb-3 flex gap-2">
            <input
              value={newMobile}
              onChange={(e) => setNewMobile(e.target.value)}
              placeholder="۰۹۱۲۳۴۵۶۷۸۹ *"
              className={INPUT_CLASS_SM}
            />
          </div>
          <button
            type="button"
            onClick={createMarketer}
            className="mb-4 w-full rounded-(--r) border border-(--mint) bg-(--mint) px-3 py-2 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105"
          >
            افزودن بازاریاب
          </button>

          {marketers === null && error ? (
            <ErrorState
              title="بارگذاری فهرست بازاریاب‌ها ناموفق بود"
              description="ارتباط با سرور برقرار نشد یا درخواست رد شد. یک‌بار دیگر تلاش کنید."
              onRetry={reload}
            />
          ) : marketers === null ? (
            <div className="text-[12.5px] text-(--ice-3)">در حال بارگذاری…</div>
          ) : marketers.length === 0 ? (
            <div className="text-[12.5px] text-(--ice-3)">هیچ بازاریابی ثبت نشده.</div>
          ) : (
            <div className="space-y-1.5">
              {marketers.map((m) => (
                <button
                  key={m.id}
                  type="button"
                  onClick={() => setSelected(m)}
                  className={`w-full rounded-(--r) border px-3 py-2 text-right text-[12.5px] transition-colors ${
                    selected?.id === m.id
                      ? "border-(--mint) bg-(--mint)/10 text-(--ice)"
                      : "border-(--edge-2) text-(--ice-2) hover:bg-(--hov)"
                  }`}
                >
                  {m.fullName} <span className="text-(--ice-3)">— {m.mobile}</span>
                </button>
              ))}
            </div>
          )}
        </div>

        <div className="rounded-(--r-lg) border border-(--edge) bg-(--pane) p-4">
          {!selected ? (
            <div className="text-[12.5px] text-(--ice-3)">یک بازاریاب را از فهرست انتخاب کنید.</div>
          ) : (
            <>
              <b className="mb-3 block text-[13.5px] text-(--ice)">{selected.fullName}</b>

              <div className="mb-4">
                <div className="mb-2 text-[11.5px] tracking-wider text-(--ice-3)">نرخ‌های پورسانت</div>
                {rates?.map((r) => (
                  <div
                    key={r.id}
                    className="mb-1.5 flex items-center justify-between rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-1.5 text-[12.5px]"
                  >
                    <span>{r.insuranceLineName}</span>
                    <span className="font-bold text-(--ice)">
                      {fa(r.ratePercent)}٪ {r.effectiveTo && <span className="text-(--ice-3)">(پایان‌یافته)</span>}
                    </span>
                  </div>
                ))}
                <div className="mt-2 flex gap-2">
                  <select
                    value={newRateLine}
                    onChange={(e) => setNewRateLine(e.target.value)}
                    className="rounded-(--r) border border-(--edge-2) bg-(--fld) px-2 py-1.5 text-[12.5px] text-(--ice)"
                  >
                    <option value="">رشته…</option>
                    {lines?.map((l) => (
                      <option key={l.id} value={l.id}>
                        {l.nameFa}
                      </option>
                    ))}
                  </select>
                  <input
                    value={newRatePercent}
                    onChange={(e) => setNewRatePercent(e.target.value)}
                    placeholder="درصد"
                    className="w-20 rounded-(--r) border border-(--edge-2) bg-(--fld) px-2 py-1.5 text-[12.5px] text-(--ice)"
                  />
                  <button
                    type="button"
                    onClick={addRate}
                    className="rounded-(--r) border border-(--mint) bg-(--mint) px-3 py-1.5 text-[12.5px] font-semibold text-(--on-mint)"
                  >
                    ثبت نرخ
                  </button>
                </div>
              </div>

              <div className="mb-4 rounded-(--r) border border-(--edge-2) bg-(--fld) p-3">
                <div className="mb-2 text-[11.5px] tracking-wider text-(--ice-3)">دسترسی پنل بازاریاب</div>
                {selected.appUserId ? (
                  <div className="flex items-center justify-between gap-2">
                    <div className="text-[12.5px] text-(--ice-2)">
                      متصل: <b className="text-(--ice)">{selected.appUserFullName}</b>{" "}
                      <span className="tabular-nums">({fa(selected.appUserMobile ?? "")})</span>
                    </div>
                    <button
                      type="button"
                      onClick={revokePanelAccess}
                      className="rounded-(--r) border border-(--ember) px-2.5 py-1.5 text-[11.5px] font-semibold text-(--ember) transition-colors hover:bg-(--ember)/10"
                    >
                      قطع دسترسی
                    </button>
                  </div>
                ) : (
                  <>
                    <div className="mb-2 grid grid-cols-3 gap-2">
                      <input
                        value={panelMobile}
                        onChange={(e) => setPanelMobile(e.target.value)}
                        placeholder="موبایل حساب *"
                        className="rounded-(--r) border border-(--edge-2) bg-(--fld) px-2.5 py-1.5 text-[12.5px] tabular-nums text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
                      />
                      <input
                        value={panelName}
                        onChange={(e) => setPanelName(e.target.value)}
                        placeholder="نام کاربر"
                        className="rounded-(--r) border border-(--edge-2) bg-(--fld) px-2.5 py-1.5 text-[12.5px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
                      />
                      <input
                        type="password"
                        value={panelPassword}
                        onChange={(e) => setPanelPassword(e.target.value)}
                        placeholder="رمز عبور (کاربر جدید)"
                        className="rounded-(--r) border border-(--edge-2) bg-(--fld) px-2.5 py-1.5 text-[12.5px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
                      />
                    </div>
                    <div className="flex items-center justify-between gap-2">
                      <span className="text-[11.5px] text-(--ice-3)">
                        اگر این موبایل قبلاً ثبت شده باشد، فقط متصل می‌شود و رمز جدید لازم نیست.
                      </span>
                      <button
                        type="button"
                        onClick={grantPanelAccess}
                        className="shrink-0 rounded-(--r) border border-(--mint) bg-(--mint) px-3 py-1.5 text-[11.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105"
                      >
                        ایجاد دسترسی پنل
                      </button>
                    </div>
                  </>
                )}
              </div>

              <div>
                <div className="mb-2 flex items-center justify-between">
                  <span className="text-[11.5px] tracking-wider text-(--ice-3)">پورسانت‌ها</span>
                </div>
                {commissions && commissions.payable > 0 && (
                  <div className="mb-2 rounded-(--r) border border-(--edge-2) bg-(--fld) p-3">
                    <div className="mb-2 text-[11.5px] tracking-wider text-(--ice-3)">
                      پرداخت {money(commissions.payable)} تومان از محل
                    </div>
                    <div className="mb-2 grid grid-cols-2 gap-2">
                      <select
                        value={payMethod}
                        onChange={(e) => setPayMethod(e.target.value as "Cash" | "BankTransfer")}
                        className="rounded-(--r) border border-(--edge-2) bg-(--pane) px-2 py-1.5 text-[12.5px] text-(--ice)"
                      >
                        <option value="Cash">نقدی (صندوق)</option>
                        <option value="BankTransfer">واریز بانکی</option>
                      </select>
                      {payMethod === "Cash" ? (
                        <select
                          value={payCashBoxId}
                          onChange={(e) => setPayCashBoxId(e.target.value)}
                          className="rounded-(--r) border border-(--edge-2) bg-(--pane) px-2 py-1.5 text-[12.5px] text-(--ice)"
                        >
                          <option value="">صندوق… *</option>
                          {cashBoxes.filter((b) => b.isActive).map((b) => (
                            <option key={b.id} value={b.id}>{b.name}</option>
                          ))}
                        </select>
                      ) : (
                        <select
                          value={payBankAccountId}
                          onChange={(e) => setPayBankAccountId(e.target.value)}
                          className="rounded-(--r) border border-(--edge-2) bg-(--pane) px-2 py-1.5 text-[12.5px] text-(--ice)"
                        >
                          <option value="">حساب بانکی… *</option>
                          {bankAccounts.filter((a) => a.isActive).map((a) => (
                            <option key={a.id} value={a.id}>{a.bankName} — {a.accountNumber}</option>
                          ))}
                        </select>
                      )}
                    </div>
                    <button
                      type="button"
                      onClick={payCommissions}
                      className="rounded-(--r) border border-(--mint) bg-(--mint) px-3 py-1 text-[11.5px] font-semibold text-(--on-mint)"
                    >
                      ثبت پرداخت پورسانت
                    </button>
                  </div>
                )}
                {commissions && (
                  <div className="mb-2 flex items-center gap-2">
                    <select
                      value={statementMonth}
                      onChange={(e) => setStatementMonth(e.target.value)}
                      className="rounded-(--r) border border-(--edge-2) bg-(--fld) px-2 py-1 text-[11.5px] text-(--ice)"
                    >
                      <option value="">همهٔ دورهها</option>
                      {recentJalaliMonths.map((m) => (
                        <option key={m} value={m}>{fa(m)}</option>
                      ))}
                    </select>
                    <button
                      type="button"
                      onClick={exportCommissions}
                      className="rounded-(--r) border border-(--edge-2) px-3 py-1 text-[11.5px] font-semibold text-(--ice-2) hover:bg-(--hov)"
                    >
                      صورتحساب کمیسیون (Excel)
                    </button>
                  </div>
                )}
                {commissions && (
                  <div className="mb-2 grid grid-cols-3 gap-2 text-center text-[11.5px]">
                    <div className="rounded-(--r) border border-(--edge-2) p-2">
                      <div className="text-(--ice-3)">در انتظار</div>
                      <div className="font-bold text-(--ice)">{money(commissions.pending)}</div>
                    </div>
                    <div className="rounded-(--r) border border-(--edge-2) p-2">
                      <div className="text-(--ice-3)">قابل پرداخت</div>
                      <div className="font-bold text-(--amber)">{money(commissions.payable)}</div>
                    </div>
                    <div className="rounded-(--r) border border-(--edge-2) p-2">
                      <div className="text-(--ice-3)">پرداخت‌شده</div>
                      <div className="font-bold text-(--moss)">{money(commissions.paid)}</div>
                    </div>
                  </div>
                )}
                {commissions?.entries.map((e) => (
                  <div key={e.id} className="mb-1 flex items-center justify-between rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-1.5 text-[11.5px]">
                    <span>
                      {e.policyNumber} {e.installmentSeqNo ? `— قسط ${fa(e.installmentSeqNo)}` : "— پیش‌پرداخت"}
                    </span>
                    <span className="text-(--ice-3)">{STATUS_LABEL[e.status] ?? e.status}</span>
                    <span className="font-bold">{money(e.amount)}</span>
                  </div>
                ))}
              </div>
            </>
          )}
        </div>
      </div>
    </div>
  );
}
