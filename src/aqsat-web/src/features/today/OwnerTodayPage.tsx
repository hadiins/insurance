import { useCallback, useEffect, useState } from "react";
import {
  BuildingsIcon,
  ChartLineUpIcon,
  ChatsCircleIcon,
  CoinsIcon,
  MegaphoneIcon,
  ShieldWarningIcon,
  StackIcon,
  WarningOctagonIcon,
} from "@phosphor-icons/react";
import type { Icon } from "@phosphor-icons/react";
import { api } from "../../lib/api";
import { fa, money } from "../../lib/persian";
import { toJalaliDateTimeDisplay, todayJalaliLongDisplay } from "../../lib/jalali";
import { ErrorBanner } from "../../components/ErrorState";
import { Table, Td, Th, Tr } from "../../components/Table";
import { useTabsStore } from "../../app/store/tabsStore";
import { SeverityBadge } from "../monitoring/SeverityBadge";

/// «امروز» برای مالک پلتفرم — owner request: the agency dashboard (اقساط، وصول، معوقات) is
/// meaningless at the platform level, because those numbers are RLS-scoped to one agency. This page
/// shows the owner's own board instead: how many agencies exist and how many wait for approval,
/// what the platform sold (policies, SMS, inquiries), and whether the system itself is healthy —
/// every number read from endpoints that already exist and are Platform.Owner-only.

interface AgencySummaryDto {
  totalAgencies: number;
  activeAgencies: number;
  policiesTotal: number;
  smsSentTotal: number;
  smsCostToman: number;
  inquiryPaymentsTotal: number;
  inquiryRevenueToman: number;
  inquiryCallsTotal: number;
}

interface AgencyRowDto {
  id: string;
  code: string;
  name: string;
  province: string | null;
  city: string | null;
  insurerName: string | null;
  isActive: boolean;
  userCount: number;
  policiesTotal: number;
  smsSentTotal: number;
  inquiryPaymentsTotal: number;
  inquiryCallsTotal: number;
  inquiryRevenueToman: number;
}

interface AgencyPageDto {
  totalCount: number;
  rows: AgencyRowDto[];
}

interface AlertOccurrenceDto {
  id: string;
  ruleName: string;
  severity: string;
  status: string;
  startedAt: string;
  lastSeenAt: string;
  observedValue: number;
  message: string;
}

interface MonitoringOverviewDto {
  totalErrors: number;
  errorRatePercent: number;
  latencyP95Ms: number;
  uptimePercent: number;
  healthStatus: string;
  activeAlerts: number;
  latestAlerts: AlertOccurrenceDto[];
  security: { criticalEvents: number; failedLogins: number };
}

interface PlatformStatusDto {
  currentVersion: string;
  maintenanceModeActive: boolean;
}

const HEALTH_LABEL: Record<string, string> = {
  Healthy: "سالم",
  Degraded: "کاهش کارایی",
  Unhealthy: "مشکل دارد",
};

export function OwnerTodayPage() {
  const openTab = useTabsStore((s) => s.openTab);

  const [summary, setSummary] = useState<AgencySummaryDto | null>(null);
  const [pending, setPending] = useState<AgencyPageDto | null>(null);
  const [overview, setOverview] = useState<MonitoringOverviewDto | null>(null);
  const [status, setStatus] = useState<PlatformStatusDto | null>(null);
  const [failedPanels, setFailedPanels] = useState<string[]>([]);
  const [reloadKey, setReloadKey] = useState(0);
  const [loading, setLoading] = useState(true);

  /// No setState before the first await: the effect that calls this must not start a second
  /// render synchronously (react-hooks/set-state-in-effect). Loading/busy flags are flipped by the
  /// reload button and by the settle handler instead.
  const load = useCallback(() => {
    const panels: [string, Promise<unknown>][] = [
      [
        "ارقام پلتفرم",
        api
          .get<AgencySummaryDto>("/platform/agencies/summary")
          .then(setSummary)
          .catch((err) => {
            setSummary(null);
            throw err;
          }),
      ],
      [
        "ثبت‌نام‌های در انتظار تأیید",
        api
          .get<AgencyPageDto>("/platform/agencies?isActive=false&pageSize=5&sortBy=name&sortDir=asc")
          .then(setPending)
          .catch((err) => {
            setPending(null);
            throw err;
          }),
      ],
      [
        "وضعیت سامانه",
        api
          .get<MonitoringOverviewDto>("/monitoring/overview?range=24h")
          .then(setOverview)
          .catch((err) => {
            setOverview(null);
            throw err;
          }),
      ],
      [
        "نسخهٔ سامانه",
        api
          .get<PlatformStatusDto>("/platform/updates/status")
          .then(setStatus)
          .catch(() => setStatus(null)),
      ],
    ];

    Promise.allSettled(panels.map(([, promise]) => promise)).then((results) => {
      const failed = results
        .map((result, index) => (result.status === "rejected" ? panels[index][0] : null))
        .filter((name): name is string => name !== null);
      setFailedPanels(failed);
      setLoading(false);
    });
  }, []);

  useEffect(() => {
    load();
  }, [load, reloadKey]);

  function reload() {
    setLoading(true);
    setFailedPanels([]);
    setReloadKey((k) => k + 1);
  }

  function openAgencyProfile(agency: { id: string; name: string }) {
    openTab({
      navType: "agency-profile",
      page: "agency-profile",
      kind: "multi-record",
      recordId: agency.id,
      title: `پروندهٔ ${agency.name}`,
      payload: { agencyId: agency.id },
    });
  }

  function openPage(navType: string, page: Parameters<typeof openTab>[0]["page"], title: string) {
    openTab({ navType, page, kind: "singleton", title });
  }

  const pendingCount = pending?.totalCount ?? null;
  const alerts = overview?.latestAlerts?.slice(0, 4) ?? [];
  const activeAlerts = overview?.activeAlerts ?? null;
  const healthLabel = overview ? HEALTH_LABEL[overview.healthStatus] ?? overview.healthStatus : "—";

  return (
    <div>
      <div className="mb-1 flex flex-wrap items-baseline justify-between gap-2">
        <h2 className="text-xl font-extrabold tracking-tight text-(--ice)">
          امروز <em className="font-extralight not-italic text-(--ice-2)">پلتفرم</em>
        </h2>
        <div className="text-[12px] text-(--ice-3)">{todayJalaliLongDisplay()}</div>
      </div>
      <div className="mb-4 flex flex-wrap items-center justify-between gap-2">
        <div className="text-[12.5px] text-(--ice-3)">
          نمای کلی پلتفرم، درخواست‌های در انتظار و وضعیت سامانه — مخصوص مالک
        </div>
        <button
          type="button"
          onClick={reload}
          disabled={loading}
          className="rounded-(--r) border border-(--edge-2) bg-(--btn-bg) px-3.5 py-1.5 text-[11.5px] font-semibold text-(--ice-2) transition-colors hover:bg-(--btn-hov) hover:text-(--ice) disabled:cursor-not-allowed disabled:opacity-50"
        >
          {loading ? "در حال بازخوانی…" : "بازخوانی"}
        </button>
      </div>

      <ErrorBanner
        message={
          failedPanels.length > 0 ? `این بخش‌ها بارگذاری نشدند: ${failedPanels.join("، ")}` : null
        }
        className="mb-4 text-[12.5px]"
      />

      <div className="mb-4 grid grid-cols-2 gap-3 lg:grid-cols-4">
        <OwnerCard
          icon={BuildingsIcon}
          label="نمایندگی‌ها"
          value={summary ? fa(summary.totalAgencies) : "—"}
          note={
            summary
              ? `${fa(summary.activeAgencies)} فعال${
                  pendingCount === null ? "" : ` · ${fa(pendingCount)} در انتظار تأیید`
                }`
              : undefined
          }
          onClick={() => openPage("agencies-management", "agencies-management", "نمایندگی‌ها")}
        />
        <OwnerCard
          icon={StackIcon}
          label="بیمه‌نامهٔ صادر‌شده (کل)"
          value={summary ? fa(summary.policiesTotal) : "—"}
          onClick={() => openPage("agencies-management", "agencies-management", "نمایندگی‌ها")}
        />
        <OwnerCard
          icon={ChatsCircleIcon}
          label="پیامک ارسال‌شده"
          value={summary ? fa(summary.smsSentTotal) : "—"}
          note={summary ? `هزینه: ${money(summary.smsCostToman)} تومان` : undefined}
        />
        <OwnerCard
          icon={ChartLineUpIcon}
          label="استعلام اعتباری"
          value={summary ? fa(summary.inquiryCallsTotal) : "—"}
          note={summary ? `${fa(summary.inquiryPaymentsTotal)} پرداخت‌شده` : undefined}
        />
        <OwnerCard
          icon={CoinsIcon}
          label="درآمد استعلام (تومان)"
          value={summary ? money(summary.inquiryRevenueToman) : "—"}
          tone="mint"
        />
        <OwnerCard
          icon={WarningOctagonIcon}
          label="هشدار فعال سامانه"
          value={activeAlerts === null ? "—" : fa(activeAlerts)}
          tone={activeAlerts !== null && activeAlerts > 0 ? "ember" : undefined}
          note={overview ? `خطا در ۲۴ ساعت: ${fa(overview.totalErrors)}` : undefined}
          onClick={() => openPage("monitoring-dashboard", "monitoring-dashboard", "پایش سامانه")}
        />
        <OwnerCard
          icon={ShieldWarningIcon}
          label="سلامت سامانه"
          value={healthLabel}
          tone={overview && overview.healthStatus !== "Healthy" ? "amber" : undefined}
          note={
            overview
              ? `آپ‌تایم ${fa(Math.round(overview.uptimePercent))}٪ · نرخ خطا ${fa(
                  Math.round(overview.errorRatePercent),
                )}٪`
              : undefined
          }
          onClick={() => openPage("security-dashboard", "security-dashboard", "امنیت سامانه")}
        />
        <OwnerCard
          icon={MegaphoneIcon}
          label="نسخهٔ سامانه"
          value={status ? fa(status.currentVersion) : "—"}
          note={status?.maintenanceModeActive ? "حالت تعمیرات فعال است" : "به‌روزرسانی آمادهٔ بررسی"}
          onClick={() => openPage("platform-updates", "platform-updates", "به‌روزرسانی سیستم")}
        />
      </div>

      <div className="grid gap-4 lg:grid-cols-2">
        <section className="rounded-(--r-lg) border border-(--edge) bg-(--pane) p-3.5">
          <div className="mb-2 flex items-center justify-between gap-2">
            <div className="text-[12.5px] font-semibold text-(--ice-2)">ثبت‌نام‌های در انتظار تأیید</div>
            {pendingCount !== null && (
              <span className="rounded-full bg-(--amber)/14 px-2 py-0.5 text-[10.5px] font-bold tabular-nums text-(--amber)">
                {fa(pendingCount)} مورد
              </span>
            )}
          </div>

          {pending === null ? (
            <div className="text-[12px] text-(--ice-3)">در حال بارگذاری…</div>
          ) : pending.rows.length === 0 ? (
            <div className="rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[12px] text-(--ice-3)">
              نمایندگی‌ای در انتظار تأیید نیست؛ همهٔ ثبت‌نام‌ها بررسی شده‌اند.
            </div>
          ) : (
            <Table>
              <thead>
                <tr>
                  {["نمایندگی", "کد", "شهر", ""].map((h) => (
                    <Th key={h}>{h}</Th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {pending.rows.map((row) => (
                  <Tr key={row.id} onClick={() => openAgencyProfile(row)}>
                    <Td className="font-semibold text-(--ice)">{row.name}</Td>
                    <Td className="tabular-nums text-(--ice-3)">{fa(row.code)}</Td>
                    <Td className="text-(--ice-3)">{row.city ?? "—"}</Td>
                    <Td>
                      <span className="rounded-(--r) border border-(--mint) bg-(--mint)/10 px-2 py-0.5 text-[11px] font-semibold text-(--mint)">
                        بررسی و تأیید
                      </span>
                    </Td>
                  </Tr>
                ))}
              </tbody>
            </Table>
          )}

          {pendingCount !== null && pending !== null && pendingCount > pending.rows.length && (
            <button
              type="button"
              onClick={() => openPage("agencies-management", "agencies-management", "نمایندگی‌ها")}
              className="mt-2 text-[11.5px] font-semibold text-(--mint) hover:underline"
            >
              دیدن همهٔ {fa(pendingCount)} مورد در صفحهٔ نمایندگی‌ها
            </button>
          )}
        </section>

        <section className="rounded-(--r-lg) border border-(--edge) bg-(--pane) p-3.5">
          <div className="mb-2 flex items-center justify-between gap-2">
            <div className="text-[12.5px] font-semibold text-(--ice-2)">هشدارهای اخیر سامانه</div>
            <button
              type="button"
              onClick={() => openPage("monitoring-dashboard", "monitoring-dashboard", "پایش سامانه")}
              className="text-[11.5px] font-semibold text-(--mint) hover:underline"
            >
              پایش سامانه
            </button>
          </div>

          {overview === null ? (
            <div className="text-[12px] text-(--ice-3)">در حال بارگذاری…</div>
          ) : alerts.length === 0 ? (
            <div className="rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[12px] text-(--ice-3)">
              در ۲۴ ساعت گذشته هشداری ثبت نشده است.
            </div>
          ) : (
            <ul className="space-y-1.5">
              {alerts.map((alert) => (
                <li
                  key={alert.id}
                  className="flex flex-wrap items-center justify-between gap-2 rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-1.5"
                >
                  <span className="flex min-w-0 items-center gap-2">
                    <SeverityBadge severity={alert.severity} />
                    <span className="truncate text-[12px] text-(--ice-2)">{alert.message}</span>
                  </span>
                  <span className="shrink-0 text-[11px] tabular-nums text-(--ice-3)">
                    {toJalaliDateTimeDisplay(alert.lastSeenAt)}
                  </span>
                </li>
              ))}
            </ul>
          )}
        </section>
      </div>
    </div>
  );
}

/** One owner metric. Plain string value (not a number): the board mixes counts, money, a health
 * word and a version string, and forcing them through a numeric card would print «—» for half. */
function OwnerCard({
  icon: Icon,
  label,
  value,
  note,
  tone,
  onClick,
}: {
  icon: Icon;
  label: string;
  value: string;
  note?: string;
  tone?: "mint" | "amber" | "ember";
  onClick?: () => void;
}) {
  const valueTone =
    tone === "mint"
      ? "text-(--mint)"
      : tone === "amber"
        ? "text-(--amber)"
        : tone === "ember"
          ? "text-(--ember)"
          : "text-(--ice)";

  return (
    <div
      onClick={onClick}
      className={`rounded-(--r-lg) border border-(--edge) bg-(--pane) p-4 ${
        onClick ? "cursor-pointer transition-colors hover:bg-(--hov)" : ""
      }`}
    >
      <div className="mb-3 flex h-10 w-10 items-center justify-center rounded-(--r) bg-(--fld)">
        <Icon size={20} className="text-(--ice-2)" />
      </div>
      <div className="text-[11px] text-(--ice-3)">{label}</div>
      <div className={`mt-1.5 text-[19px] font-extrabold tabular-nums ${valueTone}`}>{value}</div>
      {note && <div className="mt-1 text-[11px] text-(--ice-3)">{note}</div>}
    </div>
  );
}
