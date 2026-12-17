import { useEffect, useMemo, useState } from "react";
import { api, ApiError, errorMessage } from "../../lib/api";
import { StatusBadge } from "../../components/StatusBadge";
import { EmptyState } from "../../components/EmptyState";
import { HashIcon, PlusIcon, CheckCircleIcon } from "@phosphor-icons/react";
import { ErrorBanner } from "../../components/ErrorState";
import { fa } from "../../lib/persian";

interface InsuranceLineDto {
  id: string;
  nameFa: string;
  sortOrder: number;
}

interface InsuranceLineCodeDto {
  id: string;
  insuranceLineId: string;
  insuranceLineNameFa: string;
  code: string;
  title: string | null;
  isDefault: boolean;
  isActive: boolean;
  usageCount: number;
}

interface PolicyNumberFormatDto {
  id: string;
  insurerName: string;
  pattern: string;
  separator: string;
  lineCodeLength: number;
  agencyCodeLength: number;
  yearDigits: number;
  serialLength: number;
  isStrict: boolean;
}

const inputClass =
  "w-full rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[13.5px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30";

/** docs/TASK-24-POLICY-NUMBER.md §7 — settings for the two things the issuance form's locked
 * segments depend on: which numeric code maps to which line, and the tunable parts of the format
 * itself, with a live composed example.
 *
 * A line may now own several codes (ثالث usually one, بدنه/آتش‌سوزی several coverage types), each
 * with an optional title and exactly one preselected (پیش‌فرض) code. Rows are grouped by line and
 * edited in place; the bottom form adds a code to a line that has none yet. */
export function PolicyNumberSettingsPage() {
  const [lines, setLines] = useState<InsuranceLineDto[] | null>(null);
  const [codes, setCodes] = useState<InsuranceLineCodeDto[] | null>(null);
  const [format, setFormat] = useState<PolicyNumberFormatDto | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [savingId, setSavingId] = useState<string | null>(null);

  const [query, setQuery] = useState("");
  const [onlyActive, setOnlyActive] = useState(false);

  // Inline "add a code to this line" row (group headers) and the standalone form for lines that
  // still have no code at all.
  const [draftLineId, setDraftLineId] = useState<string | null>(null);
  const [draftCode, setDraftCode] = useState("");
  const [draftTitle, setDraftTitle] = useState("");
  const [newLineId, setNewLineId] = useState("");
  const [newCode, setNewCode] = useState("");
  const [newTitle, setNewTitle] = useState("");

  function reload() {
    api
      .get<InsuranceLineCodeDto[]>("/settings/policy-number/line-codes")
      .then(setCodes)
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در بارگذاری فهرست کدها"));
    api
      .get<PolicyNumberFormatDto>("/settings/policy-number/format")
      .then(setFormat)
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در بارگذاری الگوی شماره"));
  }

  useEffect(() => {
    api.get<InsuranceLineDto[]>("/insurance-lines").then(setLines).catch((err) => setError(errorMessage(err, "بارگذاری رشته‌های بیمه ناموفق بود.")));
    reload();
  }, []);

  const groups = useMemo(() => {
    if (!codes) return [];
    const q = query.trim();
    const visible = codes.filter(
      (c) =>
        (!onlyActive || c.isActive) &&
        (!q || c.code.includes(q) || (c.title ?? "").includes(q) || c.insuranceLineNameFa.includes(q)),
    );
    const byLine = new Map<string, InsuranceLineCodeDto[]>();
    for (const c of visible) {
      const list = byLine.get(c.insuranceLineId) ?? [];
      list.push(c);
      byLine.set(c.insuranceLineId, list);
    }
    const order = new Map((lines ?? []).map((l, i) => [l.id, i]));
    return [...byLine.entries()]
      .map(([lineId, list]) => ({
        lineId,
        lineName: list[0].insuranceLineNameFa,
        codes: [...list].sort(
          (a, b) => Number(b.isDefault) - Number(a.isDefault) || a.code.localeCompare(b.code),
        ),
      }))
      .sort((a, b) => (order.get(a.lineId) ?? 999) - (order.get(b.lineId) ?? 999));
  }, [codes, lines, query, onlyActive]);

  function mergeSaved(updated: InsuranceLineCodeDto, previous: InsuranceLineCodeDto) {
    setCodes(
      (prev) =>
        prev?.map((c) => {
          if (c.id === updated.id) return updated;
          // The server keeps one default per line: mirror that locally instead of refetching.
          if (updated.isDefault && c.insuranceLineId === previous.insuranceLineId) return { ...c, isDefault: false };
          return c;
        }) ?? prev,
    );
  }

  async function saveRow(c: InsuranceLineCodeDto, patch: Partial<InsuranceLineCodeDto>) {
    const next = { ...c, ...patch };
    setSavingId(c.id);
    setError(null);
    try {
      const updated = await api.put<InsuranceLineCodeDto>(`/settings/policy-number/line-codes/${c.id}`, {
        code: next.code,
        title: next.title,
        isActive: next.isActive,
        isDefault: next.isDefault,
      });
      mergeSaved(updated, c);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "به‌روزرسانی ناموفق بود.");
      reload();
    } finally {
      setSavingId(null);
    }
  }

  async function addCode(lineId: string, code: string, title: string, isDefault: boolean, reset: () => void) {
    if (!lineId || !code.trim()) return;
    setError(null);
    try {
      await api.post("/settings/policy-number/line-codes", {
        insuranceLineId: lineId,
        code: code.trim(),
        title: title.trim() || null,
        isDefault,
      });
      reset();
      reload();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "افزودن کد ناموفق بود.");
    }
  }

  async function removeCode(c: InsuranceLineCodeDto) {
    setError(null);
    try {
      await api.delete(`/settings/policy-number/line-codes/${c.id}`);
      // Optimistic: the row leaves the table immediately from the DELETE's own success, instead of
      // depending on a follow-up GET that could silently fail and leave the row looking "stuck".
      setCodes((prev) => prev?.filter((x) => x.id !== c.id) ?? prev);
      reload();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "حذف ناموفق بود.");
    }
  }

  async function saveFormat(next: PolicyNumberFormatDto) {
    setError(null);
    try {
      const updated = await api.put<PolicyNumberFormatDto>("/settings/policy-number/format", {
        separator: next.separator,
        lineCodeLength: next.lineCodeLength,
        agencyCodeLength: next.agencyCodeLength,
        yearDigits: next.yearDigits,
        serialLength: next.serialLength,
        isStrict: next.isStrict,
      });
      setFormat(updated);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "ذخیرهٔ الگو ناموفق بود.");
    }
  }

  const example = format
    ? [
        "1".padStart(format.lineCodeLength, "1").slice(0, format.lineCodeLength),
        "5".repeat(format.agencyCodeLength),
        format.yearDigits === 3 ? "405" : "1405",
        "1".padStart(format.serialLength, "0"),
      ].join(format.separator)
    : "";

  return (
    <div>
      <h2 className="mb-1 text-xl font-extrabold tracking-tight text-(--ice)">
        کدهای <em className="font-extralight not-italic text-(--ice-2)">بیمه‌نامه</em>
      </h2>
      <div className="mb-4.5 text-[12.5px] text-(--ice-3)">
        {format ? `شرکت بیمه: ${format.insurerName}` : "…"} — برای هر رشته می‌توانید چند کد ثبت کنید و یکی را
        به‌عنوان پیش‌فرض فرم صدور تعیین کنید.
      </div>

      <ErrorBanner message={error} className="mb-4.5 text-[12.5px]" />

      <div className="mb-3 flex flex-wrap items-center gap-2">
        <input
          value={query}
          onChange={(e) => setQuery(e.target.value)}
          placeholder="جستجوی کد، شرح یا رشته…"
          className="w-64 rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-1.5 text-[12.5px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
        />
        <label className="flex cursor-pointer items-center gap-1.5 text-[12px] text-(--ice-3)">
          <input type="checkbox" checked={onlyActive} onChange={(e) => setOnlyActive(e.target.checked)} />
          فقط فعال‌ها
        </label>
        <span className="ms-auto text-[11.5px] text-(--ice-3)">
          {codes ? `${fa(codes.length)} کد در ${fa(groups.length)} رشته` : ""}
        </span>
      </div>

      <div className="mb-4.5 overflow-hidden rounded-(--r-lg) border border-(--edge) bg-(--pane)">
        {codes !== null && groups.length === 0 ? (
          <EmptyState
            icon={HashIcon}
            title={codes.length === 0 ? "هنوز کدی ثبت نشده است" : "کدی با این جستجو پیدا نشد"}
            description="کد هر رشتهٔ بیمه‌ای بخشی از شمارهٔ بیمه‌نامه را می‌سازد؛ اولین کد را از فرم پایین ثبت کنید."
          />
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full min-w-[760px] border-collapse">
              <thead>
                <tr>
                  {["کد", "شرح", "پیش‌فرض", "وضعیت", ""].map((h) => (
                    <th
                      key={h}
                      className="border-b border-(--edge) px-3 py-2.5 text-right text-[10.5px] font-medium tracking-wider text-(--ice-3)"
                    >
                      {h}
                    </th>
                  ))}
                </tr>
              </thead>
              {groups.map((g) => {
                const defaultCode = g.codes.find((c) => c.isDefault);
                return (
                  <tbody key={g.lineId} className="border-t border-(--edge)">
                    <tr className="bg-(--hov)">
                      <td colSpan={5} className="px-3 py-2">
                        <div className="flex items-center gap-2">
                          <span className="text-[12.5px] font-bold text-(--ice)">{g.lineName}</span>
                          <span className="text-[11px] text-(--ice-3)">{fa(g.codes.length)} کد</span>
                          {defaultCode && (
                            <span className="text-[11px] text-(--ice-3)">
                              · پیش‌فرض: <b className="tabular-nums text-(--ice-2)">{fa(defaultCode.code)}</b>
                            </span>
                          )}
                          <button
                            type="button"
                            onClick={() => {
                              setDraftLineId(draftLineId === g.lineId ? null : g.lineId);
                              setDraftCode("");
                              setDraftTitle("");
                            }}
                            className="ms-auto flex items-center gap-1 rounded-(--r-sharp) border border-(--edge-2) px-2 py-1 text-[11.5px] text-(--ice-2) hover:border-(--mint) hover:text-(--mint)"
                          >
                            <PlusIcon size={12} /> کد جدید
                          </button>
                        </div>
                      </td>
                    </tr>

                    {g.codes.map((c) => (
                      <CodeRow
                        key={c.id}
                        code={c}
                        saving={savingId === c.id}
                        onSave={(patch) => saveRow(c, patch)}
                        onDelete={() => removeCode(c)}
                      />
                    ))}

                    {draftLineId === g.lineId && (
                      <tr className="border-t border-(--edge) bg-(--mint)/4">
                        <td className="px-3 py-2">
                          <input
                            autoFocus
                            value={draftCode}
                            onChange={(e) => setDraftCode(e.target.value.replace(/\D/g, ""))}
                            onKeyDown={(e) => {
                              if (e.key === "Enter") {
                                void addCode(g.lineId, draftCode, draftTitle, false, () => {
                                  setDraftCode("");
                                  setDraftTitle("");
                                });
                              }
                              if (e.key === "Escape") setDraftLineId(null);
                            }}
                            placeholder="کد"
                            dir="ltr"
                            className={`${inputClass} w-24 tabular-nums`}
                          />
                        </td>
                        <td className="px-3 py-2">
                          <input
                            value={draftTitle}
                            onChange={(e) => setDraftTitle(e.target.value)}
                            onKeyDown={(e) => {
                              if (e.key === "Enter") {
                                void addCode(g.lineId, draftCode, draftTitle, false, () => {
                                  setDraftCode("");
                                  setDraftTitle("");
                                });
                              }
                              if (e.key === "Escape") setDraftLineId(null);
                            }}
                            placeholder="شرح (اختیاری) — مثلاً آتش‌سوزی موجودی"
                            className={inputClass}
                          />
                        </td>
                        <td colSpan={3} className="px-3 py-2">
                          <div className="flex items-center gap-2">
                            <button
                              type="button"
                              onClick={() =>
                                void addCode(g.lineId, draftCode, draftTitle, false, () => {
                                  setDraftCode("");
                                  setDraftTitle("");
                                })
                              }
                              disabled={!draftCode.trim()}
                              className="rounded-(--r-sharp) border border-(--mint) bg-(--mint) px-3 py-1.5 text-[11.5px] font-semibold text-(--on-mint) disabled:cursor-not-allowed disabled:opacity-50"
                            >
                              افزودن
                            </button>
                            <button
                              type="button"
                              onClick={() => setDraftLineId(null)}
                              className="text-[11.5px] text-(--ice-3) hover:text-(--ice)"
                            >
                              انصراف
                            </button>
                          </div>
                        </td>
                      </tr>
                    )}
                  </tbody>
                );
              })}
            </table>
          </div>
        )}

        <div className="flex flex-wrap items-end gap-2 border-t border-(--edge) p-3">
          <div className="w-56">
            <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">افزودن به رشته</label>
            <select value={newLineId} onChange={(e) => setNewLineId(e.target.value)} className={inputClass}>
              <option value="">انتخاب کنید…</option>
              {lines?.map((l) => (
                <option key={l.id} value={l.id}>
                  {l.nameFa}
                </option>
              ))}
            </select>
          </div>
          <div className="w-28">
            <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">کد</label>
            <input
              value={newCode}
              onChange={(e) => setNewCode(e.target.value.replace(/\D/g, ""))}
              dir="ltr"
              className={`${inputClass} tabular-nums`}
            />
          </div>
          <div className="min-w-48 flex-1">
            <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">شرح (اختیاری)</label>
            <input
              value={newTitle}
              onChange={(e) => setNewTitle(e.target.value)}
              placeholder="مثلاً بدنه — خودرو صفر"
              className={inputClass}
            />
          </div>
          <button
            type="button"
            onClick={() =>
              void addCode(newLineId, newCode, newTitle, false, () => {
                setNewLineId("");
                setNewCode("");
                setNewTitle("");
              })
            }
            disabled={!newLineId || !newCode.trim()}
            className="rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105 disabled:cursor-not-allowed disabled:opacity-50"
          >
            + افزودن
          </button>
        </div>
      </div>

      {format && (
        <div className="rounded-(--r-lg) border border-(--edge) bg-(--pane) p-5">
          <div className="mb-3 text-[12.5px] font-semibold text-(--ice-2)">الگوی شماره</div>
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
            <FormatField label="جداکننده">
              <input
                value={format.separator}
                onChange={(e) => setFormat({ ...format, separator: e.target.value })}
                onBlur={() => saveFormat(format)}
                dir="ltr"
                className={inputClass}
              />
            </FormatField>
            <FormatField label="طول کد رشته">
              <input
                value={format.lineCodeLength}
                onChange={(e) => setFormat({ ...format, lineCodeLength: Number(e.target.value) || 0 })}
                onBlur={() => saveFormat(format)}
                className={inputClass}
              />
            </FormatField>
            <FormatField label="طول کد نمایندگی">
              <input
                value={format.agencyCodeLength}
                onChange={(e) => setFormat({ ...format, agencyCodeLength: Number(e.target.value) || 0 })}
                onBlur={() => saveFormat(format)}
                className={inputClass}
              />
            </FormatField>
            <FormatField label="طول سریال">
              <input
                value={format.serialLength}
                onChange={(e) => setFormat({ ...format, serialLength: Number(e.target.value) || 0 })}
                onBlur={() => saveFormat(format)}
                className={inputClass}
              />
            </FormatField>
            <FormatField label="رقم سال">
              <select
                value={format.yearDigits}
                onChange={(e) => {
                  const next = { ...format, yearDigits: Number(e.target.value) };
                  setFormat(next);
                  saveFormat(next);
                }}
                className={inputClass}
              >
                <option value={3}>سه رقم (۴۰۵)</option>
                <option value={4}>چهار رقم (۱۴۰۵)</option>
              </select>
            </FormatField>
            <FormatField label="اعتبارسنجی سخت‌گیرانهٔ طول">
              <select
                value={format.isStrict ? "yes" : "no"}
                onChange={(e) => {
                  const next = { ...format, isStrict: e.target.value === "yes" };
                  setFormat(next);
                  saveFormat(next);
                }}
                className={inputClass}
              >
                <option value="no">غیرفعال</option>
                <option value="yes">فعال</option>
              </select>
            </FormatField>
          </div>
          <div className="mt-4 text-[12.5px] text-(--ice-3)">
            نمونهٔ زنده: <span className="tabular-nums text-(--mint)" dir="ltr">{example}</span>
          </div>
        </div>
      )}
    </div>
  );
}

/** One inline-editable code row. The local draft keeps typing smooth; blur/Enter commits only when
 * something actually changed, Escape throws the edits away. */
function CodeRow({
  code: c,
  saving,
  onSave,
  onDelete,
}: {
  code: InsuranceLineCodeDto;
  saving: boolean;
  onSave: (patch: Partial<InsuranceLineCodeDto>) => void | Promise<void>;
  onDelete: () => void | Promise<void>;
}) {
  const [code, setCode] = useState(c.code);
  const [title, setTitle] = useState(c.title ?? "");

  useEffect(() => {
    setCode(c.code);
    setTitle(c.title ?? "");
  }, [c.code, c.title]);

  function commit() {
    const nextCode = code.trim();
    const nextTitle = title.trim();
    if (!nextCode || (nextCode === c.code && nextTitle === (c.title ?? ""))) return;
    void onSave({ code: nextCode, title: nextTitle || null });
  }

  return (
    <tr className={`border-t border-(--edge) ${c.isActive ? "" : "opacity-60"}`}>
      <td className="px-3 py-2">
        <input
          value={code}
          onChange={(e) => setCode(e.target.value.replace(/\D/g, ""))}
          onBlur={commit}
          onKeyDown={(e) => {
            if (e.key === "Enter") e.currentTarget.blur();
            if (e.key === "Escape") {
              setCode(c.code);
              e.currentTarget.blur();
            }
          }}
          dir="ltr"
          disabled={saving}
          className="w-24 rounded-(--r-sharp) border border-transparent bg-transparent px-2 py-1 text-[13.5px] font-semibold tabular-nums text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30 focus:bg-(--fld)"
        />
      </td>
      <td className="px-3 py-2">
        <input
          value={title}
          onChange={(e) => setTitle(e.target.value)}
          onBlur={commit}
          onKeyDown={(e) => {
            if (e.key === "Enter") e.currentTarget.blur();
            if (e.key === "Escape") {
              setTitle(c.title ?? "");
              e.currentTarget.blur();
            }
          }}
          placeholder="بدون شرح"
          disabled={saving}
          className="w-full min-w-40 rounded-(--r-sharp) border border-transparent bg-transparent px-2 py-1 text-[12.5px] text-(--ice-2) outline-none placeholder:text-(--ice-3) focus:border-(--mint) focus:bg-(--fld)"
        />
        {c.usageCount > 0 && (
          <div className="mt-0.5 px-2 text-[10.5px] text-(--ice-3)">
            در {fa(c.usageCount)} بیمه‌نامهٔ صادر‌شده استفاده شده؛ تغییر کد روی آن‌ها اثر ندارد.
          </div>
        )}
      </td>
      <td className="px-3 py-2">
        {c.isDefault ? (
          <button
            type="button"
            onClick={() => void onSave({ isDefault: false })}
            title="برداشتن پیش‌فرض"
            className="flex items-center gap-1 text-[11.5px] text-(--mint)"
          >
            <CheckCircleIcon size={13} /> پیش‌فرض
          </button>
        ) : (
          <button
            type="button"
            onClick={() => void onSave({ isDefault: true })}
            className="text-[11.5px] text-(--ice-3) underline decoration-dotted hover:text-(--ice)"
          >
            تعیین پیش‌فرض
          </button>
        )}
      </td>
      <td className="px-3 py-2">
        <button type="button" onClick={() => void onSave({ isActive: !c.isActive })}>
          <StatusBadge tone={c.isActive ? "mint" : "neutral"}>{c.isActive ? "فعال" : "غیرفعال"}</StatusBadge>
        </button>
      </td>
      <td className="px-3 py-2 text-[13.5px]">
        <button
          type="button"
          onClick={() => void onDelete()}
          disabled={c.usageCount > 0 || saving}
          title={
            c.usageCount > 0
              ? "این کد در بیمه‌نامه‌های صادر‌شده استفاده شده است؛ به‌جای حذف، غیرفعالش کنید."
              : "حذف کد"
          }
          className="text-[11.5px] text-(--ember) hover:brightness-110 disabled:cursor-not-allowed disabled:opacity-40"
        >
          حذف
        </button>
      </td>
    </tr>
  );
}

function FormatField({ label, children }: { label: string; children: React.ReactNode }) {
  return (
    <div>
      <label className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">{label}</label>
      {children}
    </div>
  );
}
