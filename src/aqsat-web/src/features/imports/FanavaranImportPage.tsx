import { useEffect, useState } from "react";
import { api, ApiError } from "../../lib/api";
import { fa } from "../../lib/persian";

interface ImportTargetFieldDto {
  key: string;
  label: string;
  required: boolean;
  type: string;
}

interface ColumnMappingResponse {
  mapping: Record<string, string> | null;
}

interface ImportCommitResponse {
  batchId: string;
  newCount: number;
  duplicateCount: number;
  failedCount: number;
}

interface ImportDryRunRow {
  rowNumber: number;
  policyNumber: string | null;
  status: "New" | "Duplicate" | "Failed" | string;
  reason: string | null;
}

const IMPORT_TYPE = "FanavaranPolicyReport";

export function FanavaranImportPage() {
  const [fields, setFields] = useState<ImportTargetFieldDto[] | null>(null);
  const [mapping, setMapping] = useState<Record<string, string>>({});
  const [mappingSaved, setMappingSaved] = useState(false);
  const [savingMapping, setSavingMapping] = useState(false);

  const [file, setFile] = useState<File | null>(null);
  const [committing, setCommitting] = useState(false);
  const [report, setReport] = useState<ImportCommitResponse | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [previewing, setPreviewing] = useState(false);
  const [dryRows, setDryRows] = useState<ImportDryRunRow[] | null>(null);

  useEffect(() => {
    Promise.all([
      api.get<ImportTargetFieldDto[]>("/imports/fanavaran/fields"),
      api.get<ColumnMappingResponse>(`/imports/column-mapping?importType=${IMPORT_TYPE}`),
    ])
      .then(([targetFields, saved]) => {
        setFields(targetFields);
        setMapping(saved.mapping ?? {});
        setMappingSaved(Boolean(saved.mapping));
      })
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در بارگذاری تنظیمات"));
  }, []);

  async function saveMapping() {
    setSavingMapping(true);
    setError(null);
    try {
      await api.put("/imports/column-mapping", { importType: IMPORT_TYPE, mapping });
      setMappingSaved(true);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "ذخیرهٔ نگاشت ناموفق بود.");
    } finally {
      setSavingMapping(false);
    }
  }

  async function dryRun() {
    if (!file) return;
    setPreviewing(true);
    setError(null);
    setDryRows(null);
    try {
      const form = new FormData();
      form.append("file", file);
      setDryRows(await api.postForm<ImportDryRunRow[]>("/imports/fanavaran/dry-run", form));
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "پیشنمایش ناموفق بود.");
    } finally {
      setPreviewing(false);
    }
  }

  async function commitFile() {
    if (!file) return;
    setCommitting(true);
    setError(null);
    setReport(null);
    try {
      const form = new FormData();
      form.append("file", file);
      const result = await api.postForm<ImportCommitResponse>("/imports/fanavaran/commit", form);
      setReport(result);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "ثبت فایل ناموفق بود.");
    } finally {
      setCommitting(false);
    }
  }

  return (
    <div>
      <h2 className="mb-1 text-xl font-extrabold tracking-tight text-(--ice)">
        آپلود <em className="font-extralight not-italic text-(--ice-2)">فایل فناوران</em>
      </h2>
      <div className="mb-4.5 text-[12.5px] text-(--ice-3)">
        گزارش بیمه‌نامه (شیت CarSalesBNVer) — نگاشت ستون‌ها را یک‌بار تنظیم کنید، بعد فایل را آپلود کنید
      </div>

      {error && (
        <div className="mb-4 rounded-(--r) border border-(--ember)/30 bg-(--ember)/10 px-3 py-2 text-[12.5px] text-(--ember)">
          {error}
        </div>
      )}

      <div className="mb-4.5 rounded-(--r-lg) border border-(--edge) bg-(--pane) p-5">
        <div className="mb-3 flex items-center justify-between">
          <b className="text-[13.5px] text-(--ice)">نگاشت ستون‌ها</b>
          {mappingSaved && <span className="text-[11.5px] text-(--mint)">ذخیره شده</span>}
        </div>

        {fields === null ? (
          <div className="text-[12.5px] text-(--ice-3)">در حال بارگذاری…</div>
        ) : (
          <>
            <div className="grid grid-cols-2 gap-3.5">
              {fields.map((field) => (
                <div key={field.key}>
                  <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">
                    {field.label}
                    {field.required && <span className="text-(--ember)"> *</span>}
                  </label>
                  <input
                    value={mapping[field.key] ?? ""}
                    onChange={(e) => setMapping((m) => ({ ...m, [field.key]: e.target.value }))}
                    placeholder="عنوان ستون در فایل اکسل"
                    className="w-full rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[13.5px] text-(--ice) outline-none focus:border-(--mint)"
                  />
                </div>
              ))}
            </div>
            <button
              type="button"
              onClick={saveMapping}
              disabled={savingMapping}
              className="mt-4 rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) shadow-[var(--gl-mint)] transition-colors hover:brightness-105 disabled:cursor-not-allowed disabled:opacity-50"
            >
              {savingMapping ? "در حال ذخیره…" : "ذخیرهٔ نگاشت"}
            </button>
          </>
        )}
      </div>

      <div className="rounded-(--r-lg) border border-(--edge) bg-(--pane) p-5">
        <b className="mb-3 block text-[13.5px] text-(--ice)">آپلود و ثبت</b>

        {!mappingSaved && (
          <div className="mb-3 rounded-(--r) border border-(--amber)/30 bg-(--amber)/10 px-3 py-2 text-[12.5px] text-(--amber)">
            قبل از آپلود، نگاشت ستون‌ها را ذخیره کنید.
          </div>
        )}

        <input
          type="file"
          accept=".xlsx"
          onChange={(e) => {
            setFile(e.target.files?.[0] ?? null);
            setDryRows(null);
          }}
          className="mb-3.5 block w-full text-[12.5px] text-(--ice-2)"
        />

        <button
          type="button"
          onClick={dryRun}
          disabled={!file || !mappingSaved || previewing}
          className="me-2 rounded-(--r) border border-(--edge-2) px-4 py-2 text-[12.5px] text-(--ice) disabled:cursor-not-allowed disabled:opacity-50"
        >
          {previewing ? "در حال بررسی…" : "پیشنمایش"}
        </button>
        <button
          type="button"
          onClick={commitFile}
          disabled={!file || !mappingSaved || committing}
          className="rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) shadow-[var(--gl-mint)] transition-colors hover:brightness-105 disabled:cursor-not-allowed disabled:opacity-50"
        >
          {committing ? "در حال ثبت…" : "آپلود و ثبت"}
        </button>

        {dryRows && <DryRunTable rows={dryRows} />}

        {report && (
          <div className="mt-4 grid grid-cols-3 gap-3">
            <ReportStat label="جدید" value={report.newCount} color="var(--mint)" />
            <ReportStat label="تکراری" value={report.duplicateCount} color="var(--amber)" />
            <ReportStat label="ناموفق" value={report.failedCount} color="var(--ember)" />
          </div>
        )}
      </div>
    </div>
  );
}

const STATUS_LABEL: Record<string, { label: string; color: string }> = {
  New: { label: "جدید", color: "var(--mint)" },
  Duplicate: { label: "تکراری", color: "var(--amber)" },
  Failed: { label: "خطا", color: "var(--ember)" },
};

/** Dry-run result: counts plus every duplicate/error row with its reason (new rows are only counted). */
function DryRunTable({ rows }: { rows: ImportDryRunRow[] }) {
  const count = (s: string) => rows.filter((r) => r.status === s).length;
  const problems = rows.filter((r) => r.status !== "New");
  return (
    <div className="mt-4">
      <div className="mb-3 grid grid-cols-3 gap-3">
        <ReportStat label="جدید" value={count("New")} color="var(--mint)" />
        <ReportStat label="تکراری" value={count("Duplicate")} color="var(--amber)" />
        <ReportStat label="خطا" value={count("Failed")} color="var(--ember)" />
      </div>
      {problems.length === 0 ? (
        <div className="text-[12.5px] text-(--mint)">همهٔ ردیفها قابل ثبت هستند.</div>
      ) : (
        <div className="max-h-80 overflow-auto rounded-(--r) border border-(--edge-2)">
          <table className="w-full text-[12.5px]">
            <thead>
              <tr className="text-(--ice-3)">
                <th className="px-3 py-2 text-start">ردیف</th>
                <th className="px-3 py-2 text-start">شمارهٔ بیمهنامه</th>
                <th className="px-3 py-2 text-start">وضعیت</th>
                <th className="px-3 py-2 text-start">علت</th>
              </tr>
            </thead>
            <tbody>
              {problems.map((r) => (
                <tr key={r.rowNumber} className="border-t border-(--edge)">
                  <td className="px-3 py-1.5">{fa(r.rowNumber)}</td>
                  <td className="px-3 py-1.5">{r.policyNumber ?? "—"}</td>
                  <td className="px-3 py-1.5" style={{ color: STATUS_LABEL[r.status]?.color }}>
                    {STATUS_LABEL[r.status]?.label ?? r.status}
                  </td>
                  <td className="px-3 py-1.5 text-(--ice-2)">{r.reason}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </div>
  );
}

function ReportStat({ label, value, color }: { label: string; value: number; color: string }) {
  return (
    <div className="rounded-(--r) border border-(--edge-2) bg-(--fld) p-3 text-center">
      <div className="text-[11.5px] text-(--ice-3)">{label}</div>
      <div className="text-lg font-bold" style={{ color }}>
        {fa(value)}
      </div>
    </div>
  );
}
