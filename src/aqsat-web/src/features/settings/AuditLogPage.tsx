import { useEffect, useState } from "react";
import { useLiveReload } from "../shell/useLiveReload";
import { api, ApiError, getActiveOrgId, getToken, errorMessage } from "../../lib/api";
import { fa } from "../../lib/persian";
import { toJalaliDateTimeDisplay } from "../../lib/jalali";
import { JalaliDateField } from "../../components/JalaliDateField";
import { EmptyState } from "../../components/EmptyState";
import { Table, Td, Th, Tr } from "../../components/Table";
import { ScrollIcon } from "@phosphor-icons/react";
import { ErrorBanner } from "../../components/ErrorState";

interface AuditLogRowDto {
  id: number;
  userDisplayName: string;
  entityType: string;
  action: string;
  description: string;
  occurredAt: string;
}

interface Facets {
  users: string[];
  entityTypes: string[];
}

const ACTION_LABEL: Record<string, string> = {
  Created: "ایجاد",
  Updated: "ویرایش",
  PaymentRecorded: "ثبت پرداخت",
  LockForceReleased: "رفع قفل اجباری",
};

const timeLabel = toJalaliDateTimeDisplay;

const fieldClass =
  "rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[13.5px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30";

export function AuditLogPage() {
  const [search, setSearch] = useState("");
  const [user, setUser] = useState("");
  const [entityType, setEntityType] = useState("");
  const [from, setFrom] = useState("");
  const [to, setTo] = useState("");
  const [facets, setFacets] = useState<Facets>({ users: [], entityTypes: [] });
  const [rows, setRows] = useState<AuditLogRowDto[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  const query = () => {
    const params = new URLSearchParams();
    if (search.trim()) params.set("search", search.trim());
    if (user) params.set("user", user);
    if (entityType) params.set("entityType", entityType);
    if (from) params.set("from", from);
    if (to) params.set("to", to);
    const s = params.toString();
    return s ? `?${s}` : "";
  };

  const reload = () => {
    api
      .get<AuditLogRowDto[]>(`/settings/audit-log${query()}`)
      .then((data) => {
        setRows(data);
        setError(null);
      })
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در بارگذاری لاگ فعالیت"));
  };

  useEffect(() => {
    api.get<Facets>("/settings/audit-log/facets").then(setFacets).catch((err) => setError(errorMessage(err, "بارگذاری فیلترهای لاگ فعالیت ناموفق بود.")));
  }, []);

  useEffect(() => {
    const handle = setTimeout(reload, 250);
    return () => clearTimeout(handle);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [search, user, entityType, from, to]);

  useLiveReload(reload);

  async function exportXlsx() {
    const headers = new Headers();
    const token = getToken();
    const orgId = getActiveOrgId();
    if (token) headers.set("Authorization", `Bearer ${token}`);
    if (orgId) headers.set("X-Organization-Id", orgId);
    const response = await fetch(`/api/settings/audit-log/export${query()}`, { headers });
    if (!response.ok) {
      setError("خروجی اکسل ناموفق بود.");
      return;
    }
    const blob = await response.blob();
    const url = URL.createObjectURL(blob);
    const link = document.createElement("a");
    link.href = url;
    link.download = "audit-log.xlsx";
    link.click();
    URL.revokeObjectURL(url);
  }

  async function exportAgencyData() {
    const headers = new Headers();
    const token = getToken();
    const orgId = getActiveOrgId();
    if (token) headers.set("Authorization", `Bearer ${token}`);
    if (orgId) headers.set("X-Organization-Id", orgId);
    const response = await fetch("/api/settings/data-export", { headers });
    if (!response.ok) {
      setError("خروجی کامل دادهها ناموفق بود.");
      return;
    }
    const blob = await response.blob();
    const url = URL.createObjectURL(blob);
    const link = document.createElement("a");
    link.href = url;
    link.download = "agency-export.zip";
    link.click();
    URL.revokeObjectURL(url);
  }

  const filtered = Boolean(search.trim() || user || entityType || from || to);

  return (
    <div>
      <h2 className="mb-1 text-xl font-extrabold tracking-tight text-(--ice)">لاگ فعالیت</h2>
      <div className="mb-4.5 text-[12.5px] text-(--ice-3)">همهٔ تغییرات ثبتشده در این نمایندگی، جدیدترین در بالا</div>

      <div className="mb-4.5 flex flex-wrap items-end gap-2">
        <input
          value={search}
          onChange={(e) => setSearch(e.target.value)}
          placeholder="جستوجو بر اساس کاربر یا شرح تغییر…"
          className={`${fieldClass} w-full max-w-xs`}
        />
        <select value={user} onChange={(e) => setUser(e.target.value)} className={fieldClass}>
          <option value="">همهٔ کاربران</option>
          {facets.users.map((u) => (
            <option key={u} value={u}>{u}</option>
          ))}
        </select>
        <select value={entityType} onChange={(e) => setEntityType(e.target.value)} className={fieldClass}>
          <option value="">همهٔ انواع رکورد</option>
          {facets.entityTypes.map((t) => (
            <option key={t} value={t}>{t}</option>
          ))}
        </select>
        <div className="w-36"><JalaliDateField value={from} onChange={setFrom} placeholder="از تاریخ" /></div>
        <div className="w-36"><JalaliDateField value={to} onChange={setTo} placeholder="تا تاریخ" /></div>
        <button
          type="button"
          onClick={exportXlsx}
          className="rounded-(--r) border border-(--edge-2) px-3 py-2 text-[12.5px] text-(--ice)"
        >
          خروجی اکسل
        </button>
        <button
          type="button"
          onClick={exportAgencyData}
          title="همهٔ دادههای این نمایندگی در یک فایل فشرده (JSON)، برای پشتیبان یا انتقال"
          className="rounded-(--r) border border-(--edge-2) px-3 py-2 text-[12.5px] text-(--ice)"
        >
          پشتیبان کامل دادهها
        </button>
      </div>

      <ErrorBanner message={error} className="mb-4.5 text-[12.5px]" />

      {!error && rows === null && <div className="text-[12.5px] text-(--ice-3)">در حال بارگذاری…</div>}

      {!error && rows !== null && (
        <>
          <div className="mb-2 text-[11.5px] text-(--ice-3)">{fa(rows.length)} رویداد{rows.length >= 200 ? " (۲۰۰ مورد آخر؛ همه در خروجی اکسل)" : ""}</div>
          {rows.length === 0 ? (
            <EmptyState
              icon={ScrollIcon}
              title="رویدادی ثبت نشده"
              description={
                filtered
                  ? "هیچ رویدادی با این فیلترها مطابقت ندارد."
                  : "هنوز فعالیتی در این نمایندگی ثبت نشده است."
              }
            />
          ) : (
            <Table>
              <thead>
                <tr>
                  {["زمان", "کاربر", "نوع رکورد", "نوع تغییر", "شرح"].map((h) => (
                    <Th key={h}>{h}</Th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {rows.map((r) => (
                  <Tr key={r.id}>
                    <Td className="py-2.5 text-(--ice-3)">{timeLabel(r.occurredAt)}</Td>
                    <Td className="py-2.5 font-semibold">{r.userDisplayName}</Td>
                    <Td className="py-2.5 text-(--ice-3)">{r.entityType}</Td>
                    <Td className="py-2.5 text-(--ice-3)">{ACTION_LABEL[r.action] ?? r.action}</Td>
                    <Td className="py-2.5">{r.description}</Td>
                  </Tr>
                ))}
              </tbody>
            </Table>
          )}
        </>
      )}
    </div>
  );
}
