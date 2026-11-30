import { useCallback, useEffect, useMemo, useState } from "react";
import { api, ApiError } from "../../lib/api";
import { fa, money, toLatinDigits } from "../../lib/persian";
import { isoLocalDaysAgo, jalaliTextToIso, toJalaliDisplay, todayIsoLocal } from "../../lib/jalali";
import { JalaliDateField } from "../../components/JalaliDateField";
import { Breadcrumb } from "../../components/Breadcrumb";
import { EmptyState } from "../../components/EmptyState";
import { StatusBadge } from "../../components/StatusBadge";
import { Table, Td, Th, Tr } from "../../components/Table";
import { CheckCircleIcon, UploadSimpleIcon, WarningIcon } from "@phosphor-icons/react";

interface ReceiptRowDto {
  paymentId: string;
  paidOn: string;
  policyNumber: string;
  customerFullName: string;
  amount: number;
  methodType: string;
  referenceNo: string | null;
  cashBoxName: string | null;
  bankAccountLabel: string | null;
  chequeNumber: string | null;
  chequeStatus: string | null;
}

interface ReceiptsReportDto {
  rows: ReceiptRowDto[];
}

interface StatementLine {
  index: number;
  dateIso: string | null;
  dateText: string;
  amount: number | null;
  reference: string;
  description: string;
}

interface MatchRow {
  line: StatementLine;
  receipt: ReceiptRowDto;
  dayGap: number;
  referenceMatched: boolean;
}

const TOLERANCE_DAYS = 3;

/** Splits a CSV/TSV bank export. Quoted fields are honoured so a description containing the
 * delimiter does not shift the columns. */
function splitRows(text: string): string[][] {
  const delimiter = ["\t", ";", ","]
    .map((d) => ({ d, count: text.split("\n")[0]?.split(d).length ?? 0 }))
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

/** Bank-statement reconciliation (v1): the file is parsed in the browser and matched against the
 * receipts the server already has for the same date range. Nothing is written — a match here is a
 * proposal the operator can verify against the receipt record. */
export function ReconciliationPage() {
  const [from, setFrom] = useState(isoLocalDaysAgo(30));
  const [to, setTo] = useState(todayIsoLocal());
  const [receipts, setReceipts] = useState<ReceiptRowDto[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [fileError, setFileError] = useState<string | null>(null);
  const [fileName, setFileName] = useState<string | null>(null);
  const [lines, setLines] = useState<StatementLine[]>([]);

  const loadReceipts = useCallback(() => {
    api
      .get<ReceiptsReportDto>(`/reports/receipts?from=${from}&to=${to}`)
      .then((data) => {
        setReceipts(data.rows);
        setError(null);
      })
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در بارگذاری دریافتی‌ها"));
  }, [from, to]);

  useEffect(() => {
    loadReceipts();
  }, [loadReceipts]);

  async function onFile(file: File) {
    setFileName(file.name);
    setFileError(null);
    const text = await file.text();
    const rows = splitRows(text);
    if (rows.length === 0) {
      setFileError("فایل خالی است.");
      return;
    }
    const header = rows[0].map((c) => toLatinDigits(c).toLowerCase());
    const find = (pattern: RegExp) => header.findIndex((c) => pattern.test(c));
    const dateCol = find(/تاریخ|date/);
    const amountCol = find(/مبلغ|amount|credit|واریز|بستانکار/);
    const refCol = find(/پیگیری|مرجع|reference|ref|شناسه/);
    const descCol = find(/شرح|توضیح|description|بابت/);
    const hasHeader = dateCol >= 0 || amountCol >= 0;
    const body = hasHeader ? rows.slice(1) : rows;
    const columns = {
      date: dateCol >= 0 ? dateCol : 0,
      amount: amountCol >= 0 ? amountCol : 1,
      ref: refCol,
      desc: descCol,
    };

    const parsed: StatementLine[] = body
      .map((cells, i) => {
        const dateText = cells[columns.date] ?? "";
        return {
          index: i + 1,
          dateIso: parseDate(dateText),
          dateText,
          amount: parseAmount(cells[columns.amount] ?? ""),
          reference: columns.ref >= 0 ? cells[columns.ref] ?? "" : "",
          description: columns.desc >= 0 ? cells[columns.desc] ?? "" : "",
        };
      })
      .filter((line) => line.amount !== null || line.dateIso !== null);

    if (parsed.length === 0) {
      setFileError("هیچ ردیف قابل‌خواندنی پیدا نشد. ستون تاریخ و مبلغ را بررسی کنید.");
      setLines([]);
      return;
    }
    setLines(parsed);
  }

  const { matches, unmatchedLines, unmatchedReceipts, unusable } = useMemo(() => {
    const used = new Set<string>();
    const matched: MatchRow[] = [];
    const unusable: StatementLine[] = [];

    for (const line of lines) {
      if (line.amount === null || line.dateIso === null) {
        unusable.push(line);
        continue;
      }
      let best: { receipt: ReceiptRowDto; gap: number; ref: boolean } | null = null;
      for (const receipt of receipts ?? []) {
        if (used.has(receipt.paymentId)) continue;
        if (Math.abs(receipt.amount - line.amount) > 0.5) continue;
        const gap = dayGap(receipt.paidOn, line.dateIso);
        if (gap > TOLERANCE_DAYS) continue;
        const ref = line.reference !== "" && receipt.referenceNo !== null &&
          (receipt.referenceNo.includes(line.reference) || line.reference.includes(receipt.referenceNo));
        const better = best === null || (ref && !best.ref) || (ref === best.ref && gap < best.gap);
        if (better) best = { receipt, gap, ref };
      }
      if (best) {
        used.add(best.receipt.paymentId);
        matched.push({ line, receipt: best.receipt, dayGap: best.gap, referenceMatched: best.ref });
      }
    }

    return {
      matches: matched,
      unmatchedLines: lines.filter(
        (l) => !matched.some((m) => m.line.index === l.index) && l.amount !== null && l.dateIso !== null,
      ),
      unmatchedReceipts: (receipts ?? []).filter((r) => !used.has(r.paymentId)),
      unusable: unusable,
    };
  }, [lines, receipts]);

  const matchedAmount = matches.reduce((sum, m) => sum + m.line.amount!, 0);
  const unmatchedAmount = unmatchedLines.reduce((sum, l) => sum + (l.amount ?? 0), 0);

  return (
    <div>
      <h2 className="mb-1 text-xl font-extrabold tracking-tight text-(--ice)">
        تطبیق <em className="font-extralight not-italic text-(--ice-2)">واریزهای بانکی</em>
      </h2>
      <div className="mb-4.5 text-[12.5px] text-(--ice-3)">
        صورت‌حساب بانک را با دریافتی‌های ثبت‌شده مقایسه می‌کند — فقط پیشنهاد تطبیق؛ هیچ سندی تغییر نمی‌کند
      </div>

      <Breadcrumb items={[{ label: "دریافت و پرداخت" }, { label: "تطبیق واریزهای بانکی" }]} />

      {error && (
        <div className="mb-4.5 rounded-(--r) border border-(--ember)/30 bg-(--ember)/10 px-3 py-2 text-[12.5px] text-(--ember)">
          {error}
        </div>
      )}

      <div className="mb-4.5 flex flex-wrap items-end gap-2.5 rounded-(--r-lg) border border-(--edge) bg-(--pane) p-4">
        <div>
          <div className="mb-1 text-[10.5px] text-(--ice-3)">از تاریخ دریافت</div>
          <JalaliDateField value={from} onChange={setFrom} className="w-36" />
        </div>
        <div>
          <div className="mb-1 text-[10.5px] text-(--ice-3)">تا تاریخ دریافت</div>
          <JalaliDateField value={to} onChange={setTo} className="w-36" />
        </div>
        <label className="inline-flex cursor-pointer items-center gap-1.5 rounded-(--r) border border-(--mint) bg-(--mint) px-3 py-2 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105">
          <UploadSimpleIcon size={15} />
          انتخاب فایل صورت‌حساب
          <input
            type="file"
            accept=".csv,.txt,text/csv,text/plain"
            className="hidden"
            onChange={(e) => {
              const file = e.target.files?.[0];
              if (file) void onFile(file);
              e.target.value = "";
            }}
          />
        </label>
        {fileName && (
          <span className="text-[11.5px] text-(--ice-3)">
            {fileName} — {fa(lines.length)} ردیف خوانده شد
          </span>
        )}
      </div>

      {fileError && (
        <div className="mb-4.5 rounded-(--r) border border-(--amber)/40 bg-(--amber)/10 px-3 py-2 text-[12.5px] text-(--amber)">
          {fileError}
        </div>
      )}

      {lines.length === 0 ? (
        <EmptyState
          icon={UploadSimpleIcon}
          title="صورت‌حسابی بارگذاری نشده"
          description="فایل CSV بانک (ستون‌های تاریخ، مبلغ و در صورت وجود شمارهٔ پیگیری/شرح) را انتخاب کنید. تاریخ شمسی و میلادی هر دو خوانده می‌شوند."
        />
      ) : (
        <>
          <div className="mb-4.5 grid grid-cols-4 gap-3">
            <StatCard label="تطبیق‌خورده" value={fa(matches.length)} hint={`${money(matchedAmount)} تومان`} tone="mint" />
            <StatCard label="واریز بدون پرداخت" value={fa(unmatchedLines.length)} hint={`${money(unmatchedAmount)} تومان`} tone="amber" />
            <StatCard label="پرداخت بدون واریز" value={fa(unmatchedReceipts.length)} hint="در همین بازه" tone="neutral" />
            <StatCard label="ردیف ناخوانا" value={fa(unusable.length)} hint="تاریخ یا مبلغ نامعتبر" tone="neutral" />
          </div>

          {unmatchedLines.length > 0 && (
            <section className="mb-5">
              <h3 className="mb-2 flex items-center gap-1.5 text-[13px] font-bold text-(--amber)">
                <WarningIcon size={14} weight="fill" /> واریزهای بدون پرداخت ثبت‌شده
              </h3>
              <Table>
                <thead>
                  <tr>
                    {["ردیف", "تاریخ", "مبلغ", "پیگیری", "شرح"].map((h) => (
                      <Th key={h}>{h}</Th>
                    ))}
                  </tr>
                </thead>
                <tbody>
                  {unmatchedLines.map((line) => (
                    <Tr key={line.index}>
                      <Td className="tabular-nums text-(--ice-3)">{fa(line.index)}</Td>
                      <Td className="tabular-nums">{line.dateIso ? toJalaliDisplay(line.dateIso) : line.dateText}</Td>
                      <Td className="tabular-nums font-bold">{money(line.amount ?? 0)}</Td>
                      <Td className="tabular-nums text-(--ice-3)" ltr>{line.reference || "—"}</Td>
                      <Td className="text-(--ice-3)">{line.description || "—"}</Td>
                    </Tr>
                  ))}
                </tbody>
              </Table>
            </section>
          )}

          {matches.length > 0 && (
            <section className="mb-5">
              <h3 className="mb-2 flex items-center gap-1.5 text-[13px] font-bold text-(--mint)">
                <CheckCircleIcon size={14} weight="fill" /> تطبیق‌های پیشنهادی
              </h3>
              <Table>
                <thead>
                  <tr>
                    {["تاریخ واریز", "مبلغ", "بیمه‌نامه", "بیمه‌گذار", "پیگیری", "اختلاف روز", ""].map((h) => (
                      <Th key={h}>{h}</Th>
                    ))}
                  </tr>
                </thead>
                <tbody>
                  {matches.map((m) => (
                    <Tr key={`${m.line.index}-${m.receipt.paymentId}`}>
                      <Td className="tabular-nums">{m.line.dateIso ? toJalaliDisplay(m.line.dateIso) : m.line.dateText}</Td>
                      <Td className="tabular-nums font-bold">{money(m.line.amount ?? 0)}</Td>
                      <Td className="font-semibold">{m.receipt.policyNumber}</Td>
                      <Td className="text-(--ice-3)">{m.receipt.customerFullName}</Td>
                      <Td className="tabular-nums text-(--ice-3)" ltr>{m.receipt.referenceNo ?? "—"}</Td>
                      <Td className="tabular-nums text-(--ice-3)">{fa(m.dayGap)}</Td>
                      <Td>
                        {m.referenceMatched ? (
                          <StatusBadge tone="mint">پیگیری یکسان</StatusBadge>
                        ) : (
                          <StatusBadge tone="neutral">مبلغ و تاریخ</StatusBadge>
                        )}
                      </Td>
                    </Tr>
                  ))}
                </tbody>
              </Table>
            </section>
          )}

          {unmatchedReceipts.length > 0 && (
            <section>
              <h3 className="mb-2 text-[13px] font-bold text-(--ice-2)">پرداخت‌های بدون واریز در فایل</h3>
              <Table>
                <thead>
                  <tr>
                    {["تاریخ", "مبلغ", "بیمه‌نامه", "بیمه‌گذار", "روش", "پیگیری"].map((h) => (
                      <Th key={h}>{h}</Th>
                    ))}
                  </tr>
                </thead>
                <tbody>
                  {unmatchedReceipts.slice(0, 100).map((r) => (
                    <Tr key={r.paymentId}>
                      <Td className="tabular-nums">{toJalaliDisplay(r.paidOn)}</Td>
                      <Td className="tabular-nums font-bold">{money(r.amount)}</Td>
                      <Td className="font-semibold">{r.policyNumber}</Td>
                      <Td className="text-(--ice-3)">{r.customerFullName}</Td>
                      <Td className="text-(--ice-3)">{r.methodType}</Td>
                      <Td className="tabular-nums text-(--ice-3)" ltr>{r.referenceNo ?? "—"}</Td>
                    </Tr>
                  ))}
                </tbody>
              </Table>
              {unmatchedReceipts.length > 100 && (
                <div className="mt-1.5 text-[11.5px] text-(--ice-3)">
                  {fa(unmatchedReceipts.length - 100)} مورد دیگر نمایش داده نشد.
                </div>
              )}
            </section>
          )}
        </>
      )}
    </div>
  );
}

function StatCard({
  label,
  value,
  hint,
  tone,
}: {
  label: string;
  value: string;
  hint: string;
  tone: "mint" | "amber" | "neutral";
}) {
  const color = tone === "mint" ? "text-(--mint)" : tone === "amber" ? "text-(--amber)" : "text-(--ice)";
  return (
    <div className="rounded-(--r-lg) border border-(--edge) bg-(--pane) p-3.5">
      <div className="mb-1 text-[10.5px] tracking-[0.14em] text-(--ice-3)">{label}</div>
      <div className={`tabular-nums text-[20px] font-extrabold ${color}`}>{value}</div>
      <div className="mt-0.5 tabular-nums text-[11px] text-(--ice-3)">{hint}</div>
    </div>
  );
}
