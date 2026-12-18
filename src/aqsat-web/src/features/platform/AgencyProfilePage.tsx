import { useCallback, useEffect, useState } from "react";
import { Bar, CartesianGrid, ComposedChart, Legend, Line, ResponsiveContainer, Tooltip, XAxis, YAxis } from "recharts";
import { api, ApiError } from "../../lib/api";
import { fa, money, toLatinDigits } from "../../lib/persian";
import { useTabsStore } from "../../app/store/tabsStore";
import { useTabKey } from "../shell/TabContext";
import { Field } from "../../components/form";
import { JalaliDateField } from "../../components/JalaliDateField";
import { ErrorBanner } from "../../components/ErrorState";
import { Table, Td, Th, Tr } from "../../components/Table";
import { toJalaliDateTimeDisplay } from "../../lib/jalali";

interface AgencyMonthlyTrendDto {
  year: number;
  month: number;
  policies: number;
  sms: number;
  inquiryPayments: number;
  inquiryCalls: number;
  inquiryRevenueToman: number;
}

interface AgencyProfileDto {
  id: string;
  code: string;
  name: string;
  province: string | null;
  city: string | null;
  insurerName: string | null;
  isActive: boolean;
  baleModuleEnabled: boolean;
  agencyCode: string | null;
  userCount: number;
  policiesIssuedTotal: number;
  policiesThisMonth: number;
  smsSentTotal: number;
  smsCostToman: number;
  inquiryPaymentsTotal: number;
  inquiryRevenueToman: number;
  inquiryCallsTotal: number;
  inquiryCallCostToman: number;
  monthlyTrend: AgencyMonthlyTrendDto[];
  verificationStartDate: string | null;
}

interface AgencyProfilePayload {
  agencyId: string;
}

/// One row of the agency's credit ledger (GET /platform/agencies/{id}/credits/history). The server
/// sends the moment as UTC "yyyy-MM-dd HH:mm" — creditWhen() turns it back into a real timestamp
/// before the Jalali formatter sees it, so the owner reads Tehran time rather than UTC.
interface AgencyCreditTransactionDto {
  id: number;
  kind: string;
  delta: number;
  balanceAfter: number;
  note: string | null;
  policyId: string | null;
  customerId: string | null;
  grantedByUserId: string | null;
  occurredAtUtc: string;
}

interface AgencyCreditHistoryDto {
  balance: number;
  items: AgencyCreditTransactionDto[];
}

const CREDIT_KIND_LABEL: Record<string, string> = {
  Grant: "اعطا",
  Consume: "مصرف استعلام",
  Refund: "بازگشت",
};

const CREDIT_KIND_CLASS: Record<string, string> = {
  Grant: "border-(--mint)/40 bg-(--mint)/10 text-(--mint)",
  Consume: "border-(--edge-2) bg-(--pane) text-(--ice-2)",
  Refund: "border-(--amber)/40 bg-(--amber)/10 text-(--amber)",
};

function creditWhen(occurredAtUtc: string): string {
  const utcWallClock = /^\d{4}-\d{2}-\d{2} \d{2}:\d{2}$/.test(occurredAtUtc);
  return toJalaliDateTimeDisplay(utcWallClock ? `${occurredAtUtc.replace(" ", "T")}:00Z` : occurredAtUtc);
}

const JALALI_MONTHS = [
  "فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور",
  "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند",
];

export function AgencyProfilePage() {
  const tabKey = useTabKey();
  const tab = useTabsStore((s) => s.tabs.find((t) => t.key === tabKey));
  const setDirty = useTabsStore((s) => s.setDirty);
  const payload = tab?.payload as AgencyProfilePayload | undefined;

  const [profile, setProfile] = useState<AgencyProfileDto | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);
  const [busy, setBusy] = useState(false);

  const [name, setName] = useState("");
  const [province, setProvince] = useState("");
  const [city, setCity] = useState("");
  const [insurerName, setInsurerName] = useState("");
  const [isActive, setIsActive] = useState(false);
  // Owner-controlled module gate (owner decision 2026-12-18) — the agency's own بله toggle has no
  // effect while this is false; off by default so a fresh agency never gets a module it hasn't
  // been sold.
  const [baleModuleEnabled, setBaleModuleEnabled] = useState(false);
  // Owner-set per-agency verification boundary (owner decision 2026-10-13). Empty string = unset
  // (every installment policy subject to verification). verificationStartDateClear is sent on save
  // only when the owner explicitly clears a previously-set date, so an untouched empty field never
  // wipes a stored value.
  const [verificationStartDate, setVerificationStartDate] = useState("");
  const [verificationStartDateClear, setVerificationStartDateClear] = useState(false);
  const [provinces, setProvinces] = useState<string[]>([]);
  const [formChanged, setFormChanged] = useState(false);

  // Verification-credit grant (owner decision 2026-10-13, change 1). The owner sells a block of
  // credits off-platform and records the sale here; each credit funds one real api.ir inquiry.
  const [creditBalance, setCreditBalance] = useState<number | null>(null);
  const [grantQty, setGrantQty] = useState("");
  const [grantNote, setGrantNote] = useState("");
  const [grantBusy, setGrantBusy] = useState(false);
  const [grantMsg, setGrantMsg] = useState<string | null>(null);
  // Credit ledger (grants, consumed inquiries and refunds) — the audit trail behind the balance.
  const [creditHistory, setCreditHistory] = useState<AgencyCreditHistoryDto | null>(null);

  const loadCreditHistory = useCallback((agencyId: string) => {
    api
      .get<AgencyCreditHistoryDto>(`/platform/agencies/${agencyId}/credits/history?take=50`)
      .then((h) => {
        setCreditHistory(h);
        // The ledger's own balance comes from the same read as the rows — keep the two in sync.
        setCreditBalance(h.balance);
      })
      .catch(() => setCreditHistory(null));
  }, []);

  useEffect(() => {
    if (!payload?.agencyId) return;
    setProfile(null);
    setError(null);
    api
      .get<AgencyProfileDto>(`/platform/agencies/${payload.agencyId}`)
      .then((p) => {
        setProfile(p);
        setName(p.name);
        setProvince(p.province ?? "");
        setCity(p.city ?? "");
        setInsurerName(p.insurerName ?? "");
        setIsActive(p.isActive);
        setBaleModuleEnabled(p.baleModuleEnabled);
        setVerificationStartDate(p.verificationStartDate ?? "");
        setVerificationStartDateClear(false);
        setFormChanged(false);
      })
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در بارگذاری پروندهٔ نمایندگی"));
    api
      .get<{ provinces: string[] }>("/platform/agencies/filters")
      .then((f) => setProvinces(f.provinces))
      .catch(() => setProvinces([]));
    api
      .get<{ balance: number }>(`/platform/agencies/${payload.agencyId}/credits`)
      .then((c) => setCreditBalance(c.balance))
      .catch(() => setCreditBalance(null));
    loadCreditHistory(payload.agencyId);
  }, [payload?.agencyId, loadCreditHistory]);

  async function grantCredits() {
    if (!profile) return;
    const qty = Number(grantQty);
    if (!Number.isInteger(qty) || qty <= 0) {
      setGrantMsg("تعداد اعتبار باید یک عدد صحیح بزرگ‌تر از صفر باشد.");
      return;
    }
    setGrantBusy(true);
    setGrantMsg(null);
    try {
      const res = await api.post<{ balance: number }>(`/platform/agencies/${profile.id}/credits/grant`, {
        quantity: qty,
        note: grantNote.trim() || null,
      });
      setCreditBalance(res.balance);
      setGrantQty("");
      setGrantNote("");
      setGrantMsg(`${qty} اعتبار اعطا شد؛ ماندهٔ جدید ${res.balance}.`);
      loadCreditHistory(profile.id);
    } catch (err) {
      setGrantMsg(err instanceof ApiError ? err.message : "اعطای اعتبار ناموفق بود.");
    } finally {
      setGrantBusy(false);
    }
  }

  useEffect(() => {
    setDirty(tabKey, formChanged);
  }, [formChanged, tabKey, setDirty]);

  async function save() {
    if (!profile) return;
    setBusy(true);
    setError(null);
    setSaved(false);
    try {
      await api.put(`/platform/agencies/${profile.id}`, {
        name: name.trim(),
        province: province || null,
        city: city.trim() || null,
        insurerName: insurerName.trim() || null,
        isActive,
        baleModuleEnabled,
        verificationStartDate: verificationStartDate || null,
        verificationStartDateClear,
      });
      const refreshed = await api.get<AgencyProfileDto>(`/platform/agencies/${profile.id}`);
      setProfile(refreshed);
      setFormChanged(false);
      setSaved(true);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "ذخیرهٔ تغییرات ناموفق بود.");
    } finally {
      setBusy(false);
    }
  }

  if (!payload?.agencyId) {
    return <div className="text-[12.5px] text-(--ice-3)">پرونده‌ای انتخاب نشده است.</div>;
  }

  if (profile === null) {
    return (
      <div>
        <h2 className="mb-4 text-xl font-extrabold tracking-tight text-(--ice)">پروندهٔ نمایندگی</h2>
        {error ? (
          <ErrorBanner message={error} className="text-[12.5px]" />
        ) : (
          <div className="text-[12.5px] text-(--ice-3)">در حال بارگذاری…</div>
        )}
      </div>
    );
  }

  const chartData = profile.monthlyTrend.map((m) => ({
    label: JALALI_MONTHS[m.month - 1] ?? fa(m.month),
    year: fa(m.year),
    policies: m.policies,
    sms: m.sms,
    inquiryPayments: m.inquiryPayments,
  }));

  return (
    <div>
      <h2 className="mb-1 text-xl font-extrabold tracking-tight text-(--ice)">پروندهٔ {profile.name}</h2>
      <div className="mb-4.5 text-[12.5px] text-(--ice-3)">کد {fa(profile.code)} — {profile.province ?? "بدون استان"}{profile.city ? ` / ${profile.city}` : ""}</div>

      <ErrorBanner message={error} className="mb-4.5 text-[12.5px]" />
      {saved && (
        <div className="mb-4.5 rounded-(--r) border border-(--mint)/30 bg-(--mint)/10 px-3 py-2 text-[12.5px] text-(--mint)">تغییرات ذخیره شد.</div>
      )}

      <div className="mb-4.5 grid grid-cols-2 gap-3 lg:grid-cols-4 xl:grid-cols-7">
        <Fig label="بیمه‌نامهٔ صادر‌شده" value={fa(profile.policiesIssuedTotal)} />
        <Fig label="بیمه‌نامهٔ این ماه" value={fa(profile.policiesThisMonth)} />
        <Fig label="پیامک ارسال‌شده" value={fa(profile.smsSentTotal)} />
        <Fig label="هزینهٔ پیامک (تومان)" value={money(profile.smsCostToman)} />
        <Fig label="پرداخت کارمزد استعلام" value={fa(profile.inquiryPaymentsTotal)} />
        <Fig label="اجرای استعلام" value={fa(profile.inquiryCallsTotal)} />
        <Fig label="درآمد استعلام (تومان)" value={money(profile.inquiryRevenueToman)} tone="mint" />
      </div>

      <div className="mb-4.5 rounded-(--r-lg) border border-(--edge) bg-(--pane) p-3.5 sm:p-5">
        <div className="mb-3 text-[12.5px] font-semibold text-(--ice-2)">روند ۱۲ ماه اخیر</div>
        {chartData.length === 0 ? (
          <div className="py-6 text-center text-[12.5px] text-(--ice-3)">داده‌ای برای نمایش روند وجود ندارد.</div>
        ) : (
          <div className="h-72" dir="ltr">
            <ResponsiveContainer width="100%" height="100%">
              <ComposedChart data={chartData} margin={{ top: 4, right: 12, left: 12, bottom: 4 }}>
                <CartesianGrid strokeDasharray="3 3" stroke="var(--edge)" />
                <XAxis dataKey="label" tick={{ fontSize: 11, fill: "var(--ice-3)" }} interval={0} angle={-28} textAnchor="end" height={52} />
                <YAxis tick={{ fontSize: 11, fill: "var(--ice-3)" }} tickFormatter={(v) => fa(v)} width={44} />
                <Tooltip
                  formatter={(value, key) => {
                    const labels: Record<string, string> = {
                      policies: "بیمه‌نامه",
                      sms: "پیامک",
                      inquiryPayments: "پرداخت استعلام",
                    };
                    return [fa(Number(value)), labels[String(key)] ?? String(key)];
                  }}
                  labelFormatter={(label, payload) =>
                    payload?.[0] ? `${label} ${payload[0].payload.year}` : String(label)
                  }
                  contentStyle={{ background: "var(--pane)", border: "1px solid var(--edge)", borderRadius: 10, fontSize: 12, direction: "rtl" }}
                  labelStyle={{ color: "var(--ice)" }}
                />
                <Legend formatter={(value) => (value === "policies" ? "بیمه‌نامه" : value === "sms" ? "پیامک" : "پرداخت استعلام")} wrapperStyle={{ fontSize: 12 }} />
                <Bar dataKey="policies" fill="var(--mint)" radius={[3, 3, 0, 0]} />
                <Bar dataKey="sms" fill="var(--ice-3)" radius={[3, 3, 0, 0]} />
                <Line dataKey="inquiryPayments" stroke="var(--ember)" strokeWidth={2} dot={false} />
              </ComposedChart>
            </ResponsiveContainer>
          </div>
        )}
      </div>

      <div className="mb-4.5 rounded-(--r-lg) border border-(--edge) bg-(--pane) p-3.5 sm:p-5">
        <div className="mb-3 text-[12.5px] font-semibold text-(--ice-2)">مشخصات نمایندگی</div>
        <div className="mb-3 grid grid-cols-2 gap-3 lg:grid-cols-4">
          <Field label="نام نمایندگی">
            <input
              value={name}
              onChange={(e) => { setName(e.target.value); setFormChanged(true); }}
              className={inputClass}
            />
          </Field>
          <Field label="استان">
            <select
              value={province}
              onChange={(e) => { setProvince(e.target.value); setFormChanged(true); }}
              className={inputClass}
            >
              <option value="">انتخاب نشده</option>
              {provinces.map((p) => (
                <option key={p} value={p}>{p}</option>
              ))}
            </select>
          </Field>
          <Field label="شهر">
            <input
              value={city}
              onChange={(e) => { setCity(e.target.value); setFormChanged(true); }}
              className={inputClass}
            />
          </Field>
          <Field label="شرکت بیمهٔ طرف قرارداد">
            <input
              value={insurerName}
              onChange={(e) => { setInsurerName(e.target.value); setFormChanged(true); }}
              className={inputClass}
            />
          </Field>
        </div>
        <label className="mb-4 flex cursor-pointer items-center gap-2.5">
          <input
            type="checkbox"
            checked={isActive}
            onChange={(e) => { setIsActive(e.target.checked); setFormChanged(true); }}
            className="h-4 w-4 accent-(--mint)"
          />
          <span className="text-[13.5px] text-(--ice)">نمایندگی فعال است</span>
        </label>
        <label className="mb-4 flex cursor-pointer items-center gap-2.5">
          <input
            type="checkbox"
            checked={baleModuleEnabled}
            onChange={(e) => { setBaleModuleEnabled(e.target.checked); setFormChanged(true); }}
            className="h-4 w-4 accent-(--mint)"
          />
          <span className="text-[13.5px] text-(--ice)">ماژول بله برای این نمایندگی فعال است</span>
        </label>

        {/* Owner-set per-agency verification boundary (owner decision 2026-10-13). Installment
            policies dated before BOTH their issue and start date skip verification (and consume no
            credit) — so an agency can backfill policies it issued before onboarding. Empty = unset =
            every installment policy subject to verification. */}
        <div className="mb-4 max-w-xs">
          <Field label="تاریخ شروع اعتبارسنجی (نمایندگی)">
            <JalaliDateField
              value={verificationStartDate}
              onChange={(iso) => {
                setVerificationStartDate(iso);
                setVerificationStartDateClear(false);
                setFormChanged(true);
              }}
            />
          </Field>
          <p className="mt-1.5 text-[11px] leading-relaxed text-(--ice-3)">
            بیمه‌نامه‌های اقساطی که تاریخ صدور <b>و</b> تاریخ شروع آن‌ها پیش از این تاریخ باشد،
            اعتبارسنجی نمی‌شوند و اعتبار هم مصرف نمی‌کنند (برای وارد کردن بیمه‌نامه‌های پیش از
            عضویت). خالی = همهٔ بیمه‌نامه‌های اقساطی مشمول اعتبارسنجی‌اند.
          </p>
          {verificationStartDate && (
            <button
              type="button"
              onClick={() => {
                setVerificationStartDate("");
                setVerificationStartDateClear(true);
                setFormChanged(true);
              }}
              className="mt-1.5 text-[11.5px] text-(--ember) underline-offset-2 hover:underline"
            >
              پاک‌کردن تاریخ (بازگشت به حالت پیش‌فرض)
            </button>
          )}
        </div>
        <div className="mb-4 grid grid-cols-2 gap-3 text-[12.5px] text-(--ice-3) lg:grid-cols-3">
          <div>کد نمایندگی: <span className="text-(--ice-2)">{fa(profile.code)}</span></div>
          <div>کد شمارهٔ بیمه‌نامه: <span className="text-(--ice-2)">{profile.agencyCode ? fa(profile.agencyCode) : "—"}</span></div>
          <div>تعداد کاربران: <span className="text-(--ice-2)">{fa(profile.userCount)}</span></div>
        </div>
        <button
          type="button"
          onClick={save}
          disabled={busy || !formChanged}
          className="rounded-(--r) border border-(--mint) bg-(--mint) px-5 py-2 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105 disabled:cursor-not-allowed disabled:opacity-50"
        >
          {busy ? "در حال ذخیره…" : "ذخیرهٔ تغییرات"}
        </button>
      </div>

      <div className="mb-4.5 rounded-(--r-lg) border border-(--edge) bg-(--pane) p-3.5 sm:p-5">
        <div className="mb-1 flex items-center justify-between">
          <div className="text-[12.5px] font-semibold text-(--ice-2)">اعتبار اعتبارسنجی</div>
          <div className="text-[12.5px] text-(--ice-3)">
            ماندهٔ فعلی:{" "}
            <span className="font-bold text-(--ice)">{creditBalance === null ? "—" : fa(creditBalance)}</span> اعتبار
          </div>
        </div>
        <p className="mb-3.5 text-[11px] leading-relaxed text-(--ice-3)">
          هر یک اعتبار معادل یک استعلام اعتباری واقعی (api.ir) است. نمایندگی این اعتبارها را از شما
          می‌خرد و به‌ازای هر مشتری جدید که نیاز به اعتبارسنجی داشته باشد یک اعتبار مصرف می‌شود.
          مبلغ فروش را جداگانه و بیرون از پلتفرم دریافت کنید و فقط فروش را اینجا ثبت کنید.
        </p>
        <div className="mb-3 flex flex-wrap items-end gap-3">
          <div className="w-40">
            <Field label="تعداد اعتبار برای اعطا">
              <input
                type="text"
                inputMode="numeric"
                value={grantQty}
                onChange={(e) => setGrantQty(toLatinDigits(e.target.value).replace(/\D/g, ""))}
                className={inputClass}
                placeholder="مثلاً ۱۰۰"
              />
            </Field>
          </div>
          <div className="min-w-48 flex-1">
            <Field label="یادداشت (اختیاری)">
              <input
                value={grantNote}
                onChange={(e) => setGrantNote(e.target.value)}
                className={inputClass}
                placeholder="مثلاً خرید ۱۰۰ اعتبار — واریز ۱۴۰۴/…"
              />
            </Field>
          </div>
          <button
            type="button"
            onClick={grantCredits}
            disabled={grantBusy}
            className="rounded-(--r) border border-(--mint) bg-(--mint) px-5 py-2 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105 disabled:cursor-not-allowed disabled:opacity-50"
          >
            {grantBusy ? "در حال اعطا…" : "اعطای اعتبار"}
          </button>
        </div>
        {grantMsg && (
          <div className="rounded-(--r) border border-(--mint)/30 bg-(--mint)/10 px-3 py-2 text-[12px] text-(--mint)">
            {grantMsg}
          </div>
        )}

        <div className="mt-4 border-t border-(--edge) pt-3.5">
          <div className="mb-2 flex flex-wrap items-center justify-between gap-2">
            <div className="text-[12.5px] font-semibold text-(--ice-2)">دفتر اعتبار</div>
            <div className="text-[11.5px] text-(--ice-3)">
              هر اعطا، مصرف و بازگشت با ماندهٔ بعد از خودش ثبت می‌شود — ۵۰ حرکت آخر.
            </div>
          </div>

          {creditHistory === null ? (
            <div className="text-[12px] text-(--ice-3)">در حال بارگذاری دفتر اعتبار…</div>
          ) : creditHistory.items.length === 0 ? (
            <div className="rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[12px] text-(--ice-3)">
              هنوز حرکتی در دفتر اعتبار این نمایندگی ثبت نشده است.
            </div>
          ) : (
            <Table>
              <thead>
                <tr>
                  {["تاریخ", "نوع", "تغییر", "مانده پس از حرکت", "توضیح"].map((h) => (
                    <Th key={h}>{h}</Th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {creditHistory.items.map((row) => (
                  <Tr key={row.id}>
                    <Td className="whitespace-nowrap tabular-nums text-(--ice-2)">{creditWhen(row.occurredAtUtc)}</Td>
                    <Td>
                      <span
                        className={`inline-block rounded-(--r) border px-2 py-0.5 text-[11px] font-semibold ${CREDIT_KIND_CLASS[row.kind] ?? CREDIT_KIND_CLASS.Consume}`}
                      >
                        {CREDIT_KIND_LABEL[row.kind] ?? row.kind}
                      </span>
                    </Td>
                    <Td>
                      {/* Sign is textual as well as coloured (AGENTS.md §1.1) — "+" / "−", never colour alone. */}
                      <span
                        className={`font-bold tabular-nums ${row.delta > 0 ? "text-(--mint)" : "text-(--ember)"}`}
                        dir="ltr"
                      >
                        {row.delta > 0 ? "+" : "−"}
                        {fa(Math.abs(row.delta))}
                      </span>
                    </Td>
                    <Td className="tabular-nums text-(--ice)">{fa(row.balanceAfter)}</Td>
                    <Td className="text-[12px] text-(--ice-3)">{row.note ?? "—"}</Td>
                  </Tr>
                ))}
              </tbody>
            </Table>
          )}
        </div>
      </div>
    </div>
  );
}

function Fig({ label, value, tone }: { label: string; value: string; tone?: "mint" }) {
  return (
    <div className="relative overflow-hidden rounded-(--r-lg) border border-(--edge) bg-(--pane) px-3.5 pt-3 pb-2.5">
      <span className={`absolute start-0 top-0 h-0.5 w-7.5 ${tone === "mint" ? "bg-(--mint)" : "bg-(--ice-3)/40"}`} />
      <div className="text-[10.5px] tracking-wider text-(--ice-3)">{label}</div>
      <div className="mt-1 text-[15px] font-bold text-(--ice)">{value}</div>
    </div>
  );
}


const inputClass =
  "w-full rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[13.5px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30";
