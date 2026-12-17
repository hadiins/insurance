import { useMemo, useState } from "react";
import { api, ApiError } from "../../lib/api";
import { fa, money, toLatinDigits } from "../../lib/persian";
import { toJalaliDisplay, todayIsoLocal, isoLocalDaysAgo, jalaliTextToIso } from "../../lib/jalali";
import { JalaliDateField } from "../../components/JalaliDateField";
import { Breadcrumb } from "../../components/Breadcrumb";
import { EmptyState } from "../../components/EmptyState";
import { StatusBadge } from "../../components/StatusBadge";
import { Table, Td, Th, Tr } from "../../components/Table";
import { DownloadSimpleIcon, UploadSimpleIcon } from "@phosphor-icons/react";
import { ErrorBanner } from "../../components/ErrorState";

interface PendingRemittanceRow {
  policyId: string;
  policyNumber: string;
  customerFullName: string;
  insuranceLineNameFa: string;
  installmentId: string | null;
  seqNo: number | null;
  amount: number;
  collectedOn: string;
}

interface StatementLine {
  index: number;
  dateIso: string | null;
  dateText: string;
  amountToman: number | null;
  reference: string;
  description: string;
}

type MatchStatus = "matched" | "amount-mismatch" | "unmatched-statement" | "unmatched-pending";

interface MatchRow {
  key: string;
  statementLine: StatementLine | null;
  pendingItem: PendingRemittanceRow | null;
  dayGap: number;
  amountGap: number;
  status: MatchStatus;
}

const STATUS_LABEL: Record<MatchStatus, string> = {
  matched: "تطابق کامل",
  "amount-mismatch": "اختلاف مبلغ",
  "unmatched-statement": "فقط در صورتحساب",
  "unmatched-pending": "فقط در وصول‌ها",
};

/** ±days around the collection date that a statement line may still be the same money (bank
 * posting delays a day or two). */
const TOLERANCE_DAYS = 3;

/** Splits a CSV/TSV export. Quoted fields are honoured so a description containing the delimiter
 * does not shift the columns. */
function splitRows(text: string): string[][] {
  const firstLine = text.split("\n")[0] ?? "";
  const delimiter = ["\t", ";", ","]
    .map((d) => ({ d, count: firstLine.split(d).length }))
    .sort((a, b) => b.count - a.count)[0]?.d ?? ",";

  const rows: string[][] = [];
  let field = "";
  let row: string[] = [];
  let quoted = false;
  for (const ch of text.replace(/\r/g, "")) {
    if (quoted) {
      if (ch === '"') quoted = false;
      else field += ch;
    } else if (ch === '"') {
      quoted = true;
    } else if (ch === delimiter) {
      row.push(field.trim());
      field = "";
    } else if (ch === "\n") {
      row.push(field.trim());
      if (row.some((c) => c !== "")) rows.push(row);
      row = [];
      field = "";
    } else {
      field += ch;
    }
  }
  row.push(field.trim());
  if (row.some((c) => c !== "")) rows.push(row);
  return rows;
}

function parseAmount(input: string): number | null {
  const latin = toLatinDigits(input).replace(/[٬,\s]/g, "");
  const negative = /^\(.*\)$/.test(latin);
  const cleaned = latin.replace(/[()]/g, "").replace(/[^\d.-]/g, "");
  const value = Number(cleaned);
  if (!Number.isFinite(value)) return null;
  return negative ? -Math.abs(value) : value;
}

function parseDate(input: string): string | null {
  const latin = toLatinDigits(input).trim();
  const gregorian = /^(\d{4})[-/](\d{1,2})[-/](\d{1,2})/.exec(latin);
  if (gregorian && Number(gregorian[1]) > 1600) {
    const iso = `${gregorian[1]}-${gregorian[2].padStart(2, "0")}-${gregorian[3].padStart(2, "0")}`;
    return Number.isNaN(Date.parse(iso)) ? null : iso;
  }
  return jalaliTextToIso(latin);
}

function dayGap(a: string, b: string): number {
  return Math.abs(new Date(a).getTime() - new Date(b).getTime()) / 86_400_000;
}

function pendingKey(r: PendingRemittanceRow): string {
  return `${r.policyId}:${r.installmentId ?? "bare"}`;
}

/** «تطبیق صورتحساب بیمه‌گر» (idea 1) — a read-only worksheet that compares an uploaded bank or
 * insurer statement (CSV/TSV) with the collections the server already holds in the pending
 * remittance queue. Nothing is written: each row is a proposal the operator verifies against the
 * receipt record. The statement file is parsed in the browser and never uploaded. */
export function InsurerReconciliationPage() {
  const [from, setFrom] = useState(isoLocalDaysAgo(30));
  const [to, setTo] = useState(todayIsoLocal());
  const [statementUnit, setStatementUnit] = useState<"Rial" | "Toman">("Rial");
  const [statementLines, setStatementLines] = useState<StatementLine[]>([]);
  const [pending, setPending] = useState<PendingRemittanceRow[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);

  async function loadPending() {
    setLoading(true);
    setError(null);
    try {
      const rows = await api.get<PendingRemittanceRow[]>("/insurer-remittances/pending");
      // The endpoint has no date filter; narrow in the browser to the range being reconciled.
      setPending(rows.filter((r) => r.collectedOn >= from && r.collectedOn <= to));
    } catch (err) {
      setPending(null);
      setError(err instanceof ApiError ? err.message : "خطا در بارگذاری وصول‌های واریزنشده");
    } finally {
      setLoading(false);
    }
  }

  function handleFile(file: File) {
    setError(null);
    const reader = new FileReader();
    reader.onerror = () => setError("خواندن فایل ناموفق بود.");
    reader.onload = () => {
      const rows = splitRows(String(reader.result ?? ""));
      const divisor = statementUnit === "Rial" ? 10 : 1;
      const lines: StatementLine[] = [];
      rows.forEach((row, i) => {
        if (row.length < 2) return;
        const dateIso = parseDate(row[0] ?? "");
        const rawAmount = parseAmount(row[1] ?? "");
        if (dateIso === null || rawAmount === null) return;
        lines.push({
          index: i,
          dateIso,
          dateText: row[0]?.trim() ?? "",
          amountToman: rawAmount / divisor,
          reference: row[2]?.trim() ?? "",
          description: row[3]?.trim() ?? "",
        });
      });
      if (lines.length === 0) {
        setError("هیچ ردیف قابل‌خوانایی در فایل پیدا نشد؛ ستون‌های تاریخ و مبلغ را بررسی کنید.");
      }
      setStatementLines(lines);
    };
    reader.readAsText(file);
  }

  const matches = useMemo<MatchRow[]>(() => {
    if (pending === null || statementLines.length === 0) return [];

    const usedPending = new Set<string>();
    const result: MatchRow[] = [];

    for (const stmt of statementLines) {
      let best: PendingRemittanceRow | null = null;
      let bestScore = Number.POSITIVE_INFINITY;
      let bestAmountGap = 0;

      if (stmt.dateIso !== null && stmt.amountToman !== null) {
        for (const cand of pending) {
          if (usedPending.has(pendingKey(cand))) continue;
          const gap = dayGap(stmt.dateIso, cand.collectedOn);
          if (gap > TOLERANCE_DAYS) continue;
          const amountGap = Math.round(stmt.amountToman - cand.amount);
          // Prefer an exact amount; among equals prefer the closest date.
          const score = Math.abs(amountGap) * 1000 + gap;
          if (score < bestScore) {
            best = cand;
            bestScore = score;
            bestAmountGap = amountGap;
          }
        }
      }

      if (best !== null) {
        usedPending.add(pendingKey(best));
        result.push({
          key: `stmt-${stmt.index}`,
          statementLine: stmt,
          pendingItem: best,
          dayGap: stmt.dateIso ? Math.round(dayGap(stmt.dateIso, best.collectedOn)) : 0,
          amountGap: bestAmountGap,
          status: bestAmountGap === 0 ? "matched" : "amount-mismatch",
        });
      } else {
        result.push({
          key: `stmt-${stmt.index}`,
          statementLine: stmt,
          pendingItem: null,
          dayGap: 0,
          amountGap: 0,
          status: "unmatched-statement",
        });
      }
    }

    for (const item of pending) {
      if (usedPending.has(pendingKey(item))) continue;
      result.push({
        key: `pending-${pendingKey(item)}`,
        statementLine: null,
        pendingItem: item,
        dayGap: 0,
        amountGap: 0,
        status: "unmatched-pending",
      });
    }

    return result;
  }, [pending, statementLines]);

  const stats = useMemo(
    () => ({
      matched: matches.filter((m) => m.status === "matched").length,
      amountMismatch: matches.filter((m) => m.status === "amount-mismatch").length,
      unmatchedStatement: matches.filter((m) => m.status === "unmatched-statement").length,
      unmatchedPending: matches.filter((m) => m.status === "unmatched-pending").length,
    }),
    [matches]
  );

  function exportCsv() {
    const header = [
      "ردیف", "تاریخ صورتحساب", "مبلغ صورتحساب (تومان)", "شماره مرجع", "توضیحات",
      "تاریخ وصول", "مبلغ وصول (تومان)", "بیمه‌نامه", "قسط", "وضعیت", "اختلاف روز", "اختلاف مبلغ (تومان)",
    ];
    const rows = matches.map((m, i) => [
      String(i + 1),
      m.statementLine?.dateText ?? "",
      m.statementLine?.amountToman ?? "",
      m.statementLine?.reference ?? "",
      m.statementLine?.description ?? "",
      m.pendingItem?.collectedOn ?? "",
      m.pendingItem?.amount ?? "",
      m.pendingItem?.policyNumber ?? "",
      m.pendingItem ? (m.pendingItem.seqNo ? `قسط ${m.pendingItem.seqNo}` : "پیش‌پرداخت/کامل") : "",
      STATUS_LABEL[m.status],
      String(m.dayGap),
      String(m.amountGap),
    ]);
    const csv = [header, ...rows]
      .map((r) => r.map((c) => `"${String(c).replace(/"/g, '""')}"`).join(","))
      .join("\n");
    const blob = new Blob(["\uFEFF" + csv], { type: "text/csv;charset=utf-8" });
    const url = URL.createObjectURL(blob);
    const a = document.createElement("a");
    a.href = url;
    a.download = `insurer-reconciliation-${todayIsoLocal()}.csv`;
    a.click();
    URL.revokeObjectURL(url);
  }

  return (
    <div>
      <h2 className="mb-1 text-xl font-extrabold tracking-tight text-(--ice)">
        تطبیق <em className="font-extralight not-italic text-(--ice-2)">صورتحساب بیمه‌گر</em>
      </h2>
      <div className="mb-4.5 text-[12.5px] text-(--ice-3)">
        مقایسهٔ وصول‌های ثبت‌شده با صورتحساب بانک/بیمه‌گر — فقط پیشنهاد تطبیق، هیچ سندی تغییر نمی‌کند
      </div>

      <Breadcrumb items={[{ label: "گزارش‌ها" }, { label: "پرداخت به بیمه‌گر" }, { label: "تطبیق صورتحساب" }]} />

      <ErrorBanner message={error} className="mb-4.5 text-[12.5px]" />

      {matches.length > 0 && (
        <div className="mb-4.5 grid grid-cols-2 gap-3 sm:grid-cols-4">
          <div className="rounded-(--r-lg) border border-(--edge) bg-(--pane) p-3.5">
            <div className="text-[10.5px] tracking-[0.16em] text-(--ice-3)">تطابق کامل</div>
            <div className="text-[20px] font-extrabold text-(--moss)">{fa(stats.matched)}</div>
          </div>
          <div className="rounded-(--r-lg) border border-(--edge) bg-(--pane) p-3.5">
            <div className="text-[10.5px] tracking-[0.16em] text-(--ice-3)">اختلاف مبلغ</div>
            <div className="text-[20px] font-extrabold text-(--amber)">{fa(stats.amountMismatch)}</div>
          </div>
          <div className="rounded-(--r-lg) border border-(--edge) bg-(--pane) p-3.5">
            <div className="text-[10.5px] tracking-[0.16em] text-(--ice-3)">فقط در صورتحساب</div>
            <div className="text-[20px] font-extrabold text-(--ember)">{fa(stats.unmatchedStatement)}</div>
          </div>
          <div className="rounded-(--r-lg) border border-(--edge) bg-(--pane) p-3.5">
            <div className="text-[10.5px] tracking-[0.16em] text-(--ice-3)">فقط در وصول‌ها</div>
            <div className="text-[20px] font-extrabold text-(--ember)">{fa(stats.unmatchedPending)}</div>
          </div>
        </div>
      )}

      <div className="mb-4.5 rounded-(--r-lg) border border-(--edge) bg-(--pane) p-3.5 sm:p-5">
        <div className="mb-3 flex flex-wrap items-end gap-3">
          <div>
            <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">از تاریخ وصول</label>
            <JalaliDateField value={from} onChange={setFrom} className="w-40" />
          </div>
          <div>
            <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">تا تاریخ وصول</label>
            <JalaliDateField value={to} onChange={setTo} className="w-40" />
          </div>
          <button
            type="button"
            onClick={() => void loadPending()}
            disabled={loading}
            className="rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105 disabled:cursor-not-allowed disabled:opacity-50"
          >
            {loading ? "در حال بارگذاری…" : "بارگذاری وصول‌های واریزنشده"}
          </button>
          {pending !== null && (
            <span className="text-[12px] text-(--ice-3)">{fa(pending.length)} مورد در بازه</span>
          )}
        </div>

        <div className="border-t border-(--edge) pt-4">
          <div className="mb-3 flex flex-wrap items-end gap-3">
            <div>
              <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">واحد مبالغ صورتحساب</label>
              <select
                value={statementUnit}
                onChange={(e) => setStatementUnit(e.target.value as "Rial" | "Toman")}
                className="rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[13px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
              >
                <option value="Rial">ریال</option>
                <option value="Toman">تومان</option>
              </select>
            </div>
            <div>
              <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">فایل صورتحساب (CSV/TSV)</label>
              <label className="inline-flex cursor-pointer items-center gap-1.5 rounded-(--r) border border-(--mint) bg-(--mint) px-3 py-2 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105">
                <UploadSimpleIcon size={15} />
                انتخاب فایل
                <input
                  type="file"
                  accept=".csv,.txt,.tsv,text/csv,text/plain"
                  className="hidden"
                  onChange={(e) => {
                    const file = e.target.files?.[0];
                    if (file) handleFile(file);
                    e.target.value = "";
                  }}
                />
              </label>
            </div>
            {statementLines.length > 0 && (
              <span className="text-[12px] text-(--ice-3)">{fa(statementLines.length)} ردیف خوانده شد</span>
            )}
            {matches.length > 0 && (
              <button
                type="button"
                onClick={exportCsv}
                className="ms-auto rounded-(--r) border border-(--edge-2) bg-(--btn-bg) px-4 py-2 text-[12.5px] font-semibold text-(--ice-2) transition-colors hover:bg-(--btn-hov) hover:text-(--ice)"
              >
                <DownloadSimpleIcon size={15} className="me-1 inline-block align-middle" />
                خروجی نتایج (CSV)
              </button>
            )}
          </div>

          <div className="rounded-(--r) bg-(--fld)/50 p-2.5 text-[11.5px] leading-relaxed text-(--ice-3)">
            ستون‌های فایل به ترتیب: تاریخ، مبلغ، شمارهٔ مرجع (اختیاری)، توضیحات (اختیاری). جداکنندهٔ
            کاما/تب/نقطه‌ویرگول خودکار شناسایی می‌شود. تطبیق با تحمل ±{fa(TOLERANCE_DAYS)} روز روی تاریخ
            و نزدیک‌ترین مبلغ انجام می‌شود؛ واحد مبالغ فایل را انتخاب کنید.
          </div>
        </div>
      </div>

      {statementLines.length === 0 ? (
        <EmptyState
          icon={UploadSimpleIcon}
          title="صورتحسابی بارگذاری نشده"
          description="فایل CSV/TSV بانک یا بیمه‌گر را انتخاب کنید تا ردیف‌ها با وصول‌های ثبت‌شده مقایسه شوند."
        />
      ) : (
        <div className="overflow-hidden rounded-(--r-lg) border border-(--edge) bg-(--pane)">
          <div className="border-b border-(--edge) px-3 py-2.5 text-[12.5px] font-semibold text-(--ice-2)">
            نتایج تطبیق
            <span className="ms-2 text-[11.5px] font-normal text-(--ice-3)">{fa(matches.length)} ردیف</span>
          </div>
          <div className="table-scroll overflow-x-auto">
            <Table plain>
              <thead>
                <tr>
                  {["ردیف", "تاریخ صورتحساب", "مبلغ صورتحساب", "مرجع", "تاریخ وصول", "مبلغ وصول", "بیمه‌نامه", "قسط", "وضعیت", "اختلاف روز", "اختلاف مبلغ"].map((h) => (
                    <Th key={h}>{h}</Th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {matches.map((m, i) => (
                  <Tr key={m.key}>
                    <Td className="py-2.5 tabular-nums text-(--ice-3)">{fa(i + 1)}</Td>
                    <Td className="py-2.5 !text-[12.5px] tabular-nums text-(--ice-3)">
                      {m.statementLine?.dateText || (m.pendingItem ? toJalaliDisplay(m.pendingItem.collectedOn) : "—")}
                    </Td>
                    <Td className="py-2.5 font-bold tabular-nums">
                      {m.statementLine?.amountToman != null
                        ? money(m.statementLine.amountToman)
                        : m.pendingItem
                          ? money(m.pendingItem.amount)
                          : "—"}
                    </Td>
                    <Td className="py-2.5 !text-[12.5px] text-(--ice-3)">{m.statementLine?.reference || "—"}</Td>
                    <Td className="py-2.5 !text-[12.5px] tabular-nums text-(--ice-2)">
                      {m.pendingItem ? toJalaliDisplay(m.pendingItem.collectedOn) : "—"}
                    </Td>
                    <Td className="py-2.5 font-bold tabular-nums">{m.pendingItem ? money(m.pendingItem.amount) : "—"}</Td>
                    <Td className="py-2.5 !text-[12.5px] tabular-nums text-(--ice-3)">{m.pendingItem?.policyNumber ?? "—"}</Td>
                    <Td className="py-2.5 !text-[12.5px] text-(--ice-3)">
                      {m.pendingItem ? (m.pendingItem.seqNo ? `قسط ${fa(m.pendingItem.seqNo)}` : "پیش‌پرداخت/کامل") : "—"}
                    </Td>
                    <Td className="py-2.5">
                      {m.status === "matched" && <StatusBadge tone="moss">تطابق کامل</StatusBadge>}
                      {m.status === "amount-mismatch" && <StatusBadge tone="amber">اختلاف مبلغ</StatusBadge>}
                      {m.status === "unmatched-statement" && <StatusBadge tone="ember">فقط در صورتحساب</StatusBadge>}
                      {m.status === "unmatched-pending" && <StatusBadge tone="ember">فقط در وصول‌ها</StatusBadge>}
                    </Td>
                    <Td className="py-2.5 !text-[12.5px] tabular-nums text-(--ice-3)">{m.dayGap === 0 ? "—" : fa(m.dayGap)}</Td>
                    <Td className={`py-2.5 font-bold tabular-nums ${m.amountGap !== 0 ? "text-(--amber)" : "text-(--ice-3)"}`}>
                      {m.amountGap === 0 ? "—" : money(m.amountGap)}
                    </Td>
                  </Tr>
                ))}
              </tbody>
            </Table>
          </div>
        </div>
      )}
    </div>
  );
}
