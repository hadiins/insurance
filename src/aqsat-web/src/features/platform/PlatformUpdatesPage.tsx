import { useEffect, useRef, useState } from "react";
import * as signalR from "@microsoft/signalr";
import { api, ApiError, getToken, errorMessage } from "../../lib/api";
import { fa } from "../../lib/persian";
import { toJalaliDateTimeDisplay } from "../../lib/jalali";
import { EmptyState } from "../../components/EmptyState";
import { Table, Td, Th, Tr } from "../../components/Table";
import { ArrowsClockwiseIcon, ClockIcon, PackageIcon, RecordIcon, WarningIcon, XCircleIcon } from "@phosphor-icons/react";
import { ErrorBanner } from "../../components/ErrorState";

interface PlatformStatusDto {
  currentVersion: string;
  maintenanceModeActive: boolean;
  maintenanceEstimatedEndsAt: string | null;
}

interface UpdatePackageDto {
  id: string;
  version: string;
  releaseNotesFa: string;
  hasDbMigration: boolean;
  isSecurityUpdate: boolean;
  publishedAt: string;
}

interface UpdateRunDto {
  id: string;
  fromVersion: string;
  toVersion: string;
  startedByFullName: string;
  startedAt: string;
  completedAt: string | null;
  status: "Running" | "Success" | "Failed" | "RolledBack";
  currentStage: string;
  progressPercent: number;
  errorMessage: string | null;
  errorDetail: string | null;
}

interface LiveProgress {
  stage: string;
  status: string;
  percentComplete: number;
  errorMessage: string | null;
}

const STAGE_LABEL: Record<string, string> = {
  VerifyingSignature: "بررسی امضا",
  BackingUpDatabase: "پشتیبان‌گیری دیتابیس",
  PullingImage: "دانلود بسته",
  RecreatingContainer: "جابه‌جایی کانتینر",
  HealthChecking: "بررسی سلامت",
  Done: "پایان",
  RolledBack: "بازگشت داده‌شد",
  PreparingMaintenanceWindow: "آماده‌سازی پنجرهٔ تعمیر",
};

const STATUS_LABEL: Record<string, string> = {
  Running: "در حال اجرا",
  Success: "موفق",
  Failed: "ناموفق",
  RolledBack: "بازگشت‌داده‌شد",
};

export function PlatformUpdatesPage() {
  const [status, setStatus] = useState<PlatformStatusDto | null>(null);
  const [packages, setPackages] = useState<UpdatePackageDto[] | null>(null);
  const [history, setHistory] = useState<UpdateRunDto[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  const [otpPackage, setOtpPackage] = useState<UpdatePackageDto | null>(null);
  const [otpSent, setOtpSent] = useState(false);
  const [otpCode, setOtpCode] = useState("");
  const [mobileMasked, setMobileMasked] = useState<string | null>(null);
  const [otpError, setOtpError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const [activeRun, setActiveRun] = useState<UpdateRunDto | null>(null);
  const [liveProgress, setLiveProgress] = useState<LiveProgress | null>(null);

  const [rollbackImageTag, setRollbackImageTag] = useState("");

  const connectionRef = useRef<signalR.HubConnection | null>(null);

  function reload() {
    api.get<PlatformStatusDto>("/platform/updates/status").then(setStatus).catch((err) => setError(errorMessage(err, "بارگذاری وضعیت سامانه ناموفق بود.")));
    api.get<UpdatePackageDto[]>("/platform/updates/packages").then(setPackages).catch((err) => setError(errorMessage(err, "بارگذاری بسته‌های به‌روزرسانی ناموفق بود.")));
    api.get<UpdateRunDto[]>("/platform/updates/history").then(setHistory).catch((err) => setError(errorMessage(err, "بارگذاری سابقهٔ به‌روزرسانی‌ها ناموفق بود.")));
    api
      .get<UpdateRunDto | null>("/platform/updates/current")
      .then((run) => setActiveRun(run))
      .catch((err) => setError(errorMessage(err, "بارگذاری به‌روزرسانی در حال اجرا ناموفق بود.")));
  }

  useEffect(reload, []);

  useEffect(() => {
    const connection = new signalR.HubConnectionBuilder()
      .withUrl("/hubs/platform", { accessTokenFactory: () => getToken() ?? "" })
      .withAutomaticReconnect()
      .build();
    connectionRef.current = connection;

    connection.on("UpdateProgress", (payload: LiveProgress) => {
      setLiveProgress(payload);
      if (payload.status !== "Running") {
        // Give the server a moment to finish persisting before we re-pull the authoritative record.
        setTimeout(reload, 500);
      }
    });
    connection.on("MaintenanceModeChanged", () => reload());

    connection.start().catch((err) => setError(errorMessage(err, "اتصال زنده به پیشرفت به‌روزرسانی برقرار نشد؛ برای دیدن وضعیت، صفحه را بازخوانی کنید.")));
    return () => {
      connection.stop().catch((err) => console.warn("PlatformUpdatesPage: hub stop failed", err));
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  async function requestOtp(pkg: UpdatePackageDto) {
    setError(null);
    setOtpPackage(pkg);
    setOtpSent(false);
    setOtpCode("");
    setOtpError(null);
    try {
      const result = await api.post<{ sent: boolean; mobileMasked: string | null }>("/platform/updates/otp", {});
      if (result.sent) {
        setOtpSent(true);
        setMobileMasked(result.mobileMasked);
      } else {
        // The API no longer pretends success when the SMS provider (api.ir) failed — surface it
        // and let the user retry instead of staring at an eternal "sending..." state.
        setOtpError("ارسال پیامک تأیید ناموفق بود. سرویس پیامک را از تنظیمات api.ir بررسی کنید و دوباره تلاش کنید.");
      }
    } catch (err) {
      setOtpError(err instanceof ApiError ? err.message : "ارسال کد تأیید ناموفق بود.");
    }
  }

  async function confirmStart() {
    if (!otpPackage || !otpCode.trim()) return;
    setBusy(true);
    setError(null);
    try {
      const run = await api.post<UpdateRunDto>(`/platform/updates/${otpPackage.id}/start`, { otpCode: otpCode.trim() });
      setActiveRun(run);
      setOtpPackage(null);
      setOtpCode("");
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "شروع به‌روزرسانی ناموفق بود.");
    } finally {
      setBusy(false);
    }
  }

  async function yankPackage(pkg: UpdatePackageDto) {
    setError(null);
    try {
      await api.post(`/platform/updates/packages/${pkg.id}/yank`, {});
      reload();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "لغو نسخه ناموفق بود.");
    }
  }

  async function rollback() {
    if (!rollbackImageTag.trim()) return;
    setBusy(true);
    setError(null);
    try {
      await api.post("/platform/updates/rollback", { toImageTag: rollbackImageTag.trim() });
      setRollbackImageTag("");
      reload();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "بازگشت ناموفق بود.");
    } finally {
      setBusy(false);
    }
  }

  function copyReport(run: UpdateRunDto) {
    const report = [
      `نسخه: ${run.fromVersion} → ${run.toVersion}`,
      `وضعیت: ${STATUS_LABEL[run.status] ?? run.status}`,
      `مرحله: ${STAGE_LABEL[run.currentStage] ?? run.currentStage}`,
      `شروع: ${run.startedAt}`,
      run.completedAt ? `پایان: ${run.completedAt}` : null,
      run.errorMessage ? `خطا: ${run.errorMessage}` : null,
      run.errorDetail ? `جزئیات:\n${run.errorDetail}` : null,
    ]
      .filter(Boolean)
      .join("\n");
    navigator.clipboard.writeText(report).catch((err) => setError(errorMessage(err, "کپی گزارش در حافظه ناموفق بود.")));
  }

  const displayedRun = activeRun;
  const displayedProgress = liveProgress?.percentComplete ?? displayedRun?.progressPercent ?? 0;
  const displayedStage = liveProgress?.stage ?? displayedRun?.currentStage;

  return (
    <div>
      <h2 className="mb-1 text-xl font-extrabold tracking-tight text-(--ice)">
        به‌روزرسانی <em className="font-extralight not-italic text-(--ice-2)">سامانه</em>
      </h2>
      <div className="mb-4.5 text-[12.5px] text-(--ice-3)">این صفحه فقط برای مالک پلتفرم است — نمایندگی‌ها آن را نمی‌بینند</div>

      <ErrorBanner message={error} className="mb-4.5 text-[12.5px]" />

      {status && (
        <div className="mb-4.5 rounded-(--r-lg) border border-(--edge) bg-(--pane) p-5">
          <div className="mb-1 text-[10.5px] text-(--ice-3)">نسخهٔ فعلی</div>
          <div className="text-[20px] font-extrabold text-(--ice)">{status.currentVersion}</div>
          {status.maintenanceModeActive && (
            <div className="mt-2 flex items-center gap-1.5 text-[12.5px] font-semibold text-(--amber)">
              <RecordIcon size={13} weight="fill" className="shrink-0" />
              سامانه در حال به‌روزرسانی است
            </div>
          )}
        </div>
      )}

      {displayedRun && displayedRun.status === "Running" && (
        <div className="mb-4.5 rounded-(--r-lg) border border-(--mint)/30 bg-(--mint)/6 p-5">
          <div className="mb-3 text-[13.5px] font-bold text-(--ice)">
            به‌روزرسانی به {displayedRun.toVersion} — {fa(displayedProgress)}٪
          </div>
          <div className="mb-3 h-2 overflow-hidden rounded-full bg-(--fld)">
            <div className="h-full bg-(--mint) transition-all" style={{ width: `${displayedProgress}%` }} />
          </div>
          <div className="text-[12.5px] text-(--ice-3)">
            مرحلهٔ فعلی: {STAGE_LABEL[displayedStage ?? ""] ?? displayedStage}
          </div>
          <div className="mt-3 flex items-center gap-1.5 text-[11.5px] text-(--ice-3)">
            <WarningIcon size={13} className="shrink-0 text-(--amber)" />
            بستن این صفحه به‌روزرسانی را متوقف نمی‌کند
          </div>
        </div>
      )}

      {displayedRun && (displayedRun.status === "Failed" || displayedRun.status === "RolledBack") && (
        <div className="mb-4.5 rounded-(--r-lg) border border-(--ember)/30 bg-(--ember)/8 p-5">
          <div className="mb-1 flex items-center gap-1.5 text-[14px] font-bold text-(--ember)">
            <XCircleIcon size={17} weight="fill" className="shrink-0" />
            به‌روزرسانی ناموفق بود
          </div>
          <div className="mb-2 text-[12.5px] text-(--ice-2)">{displayedRun.errorMessage}</div>
          {displayedRun.status === "RolledBack" && (
            <div className="mb-3 flex items-center gap-1.5 text-[12.5px] text-(--mint)">
              <ArrowsClockwiseIcon size={14} weight="bold" className="shrink-0" />
              بازگشت خودکار انجام شد — نسخهٔ {displayedRun.fromVersion} فعال است
            </div>
          )}
          <button
            type="button"
            onClick={() => copyReport(displayedRun)}
            className="rounded-(--r) border border-(--edge-2) px-3 py-1.5 text-[11.5px] text-(--ice-3) transition-colors hover:bg-(--hov)"
          >
            کپی برای پشتیبانی
          </button>
        </div>
      )}

      <div className="mb-4.5">
        <div className="mb-2 text-[12.5px] font-semibold text-(--ice-2)">نسخه‌های موجود</div>
        {packages === null ? (
          <div className="text-[12.5px] text-(--ice-3)">در حال بارگذاری…</div>
        ) : packages.length === 0 ? (
          <EmptyState
            icon={PackageIcon}
            title="نسخهٔ جدیدی موجود نیست"
            description="به‌روزترین نسخهٔ منتشر‌شده در حال حاضر روی سامانه در حال اجراست."
          />
        ) : (
          <div className="space-y-2">
            {packages.map((pkg) => (
              <div key={pkg.id} className="rounded-(--r-lg) border border-(--edge) bg-(--pane) p-4">
                <div className="mb-1.5 flex items-center justify-between">
                  <b className="text-[13.5px] text-(--ice)">نسخهٔ {pkg.version}</b>
                  <div className="flex items-center gap-1.5">
                    {pkg.isSecurityUpdate && <span className="rounded-full bg-(--ember)/13 px-2 py-0.5 text-[10.5px] text-(--ember)">امنیتی</span>}
                    {pkg.hasDbMigration && <span className="rounded-full bg-(--amber)/13 px-2 py-0.5 text-[10.5px] text-(--amber)">تغییر ساختار دیتابیس</span>}
                  </div>
                </div>
                <div className="mb-3 whitespace-pre-line text-[12.5px] text-(--ice-3)">{pkg.releaseNotesFa}</div>
                <div className="flex gap-2">
                  <button
                    type="button"
                    disabled={Boolean(displayedRun && displayedRun.status === "Running")}
                    onClick={() => requestOtp(pkg)}
                    className="rounded-(--r) border border-(--mint) bg-(--mint) px-3 py-1.5 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105 disabled:cursor-not-allowed disabled:opacity-50"
                  >
                    اجرای به‌روزرسانی
                  </button>
                  <button
                    type="button"
                    onClick={() => yankPackage(pkg)}
                    className="rounded-(--r) border border-(--edge-2) px-3 py-1.5 text-[12.5px] text-(--ice-3) transition-colors hover:bg-(--hov)"
                  >
                    لغو این نسخه
                  </button>
                </div>
              </div>
            ))}
          </div>
        )}
      </div>

      {otpPackage && (
        <div className="fixed inset-0 z-50 grid place-items-center bg-black/50 px-4">
          <div className="w-full max-w-sm rounded-(--r-lg) border border-(--edge) bg-(--pane) p-5">
            <b className="mb-3 block text-[14px] text-(--ice)">تأیید دومرحله‌ای — به‌روزرسانی به {otpPackage.version}</b>
            {otpError ? (
              <>
                <ErrorBanner message={otpError} className="mb-3 text-[12.5px]" />
                <div className="mb-1">
                  <button
                    type="button"
                    onClick={() => requestOtp(otpPackage)}
                    className="rounded-(--r) border border-(--edge-2) px-3 py-1.5 text-[11.5px] text-(--ice-3) transition-colors hover:bg-(--hov)"
                  >
                    ارسال دوبارهٔ کد
                  </button>
                </div>
              </>
            ) : !otpSent ? (
              <div className="text-[12.5px] text-(--ice-3)">در حال ارسال کد…</div>
            ) : (
              <>
                <div className="mb-3 text-[12.5px] text-(--ice-3)">کدی به شمارهٔ {mobileMasked} ارسال شد.</div>
                <input
                  value={otpCode}
                  onChange={(e) => setOtpCode(e.target.value)}
                  placeholder="کد ۶ رقمی"
                  maxLength={6}
                  className="mb-3 w-full rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-center text-[16px] tracking-[0.3em] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
                />
              </>
            )}
            <div className="flex gap-2">
              <button
                type="button"
                disabled={busy || !otpSent || otpCode.trim().length !== 6}
                onClick={confirmStart}
                className="flex-1 rounded-(--r) border border-(--mint) bg-(--mint) px-3 py-2 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105 disabled:cursor-not-allowed disabled:opacity-50"
              >
                {busy ? "در حال شروع…" : "تأیید و شروع"}
              </button>
              <button
                type="button"
                onClick={() => setOtpPackage(null)}
                className="rounded-(--r) border border-(--edge-2) px-3 py-2 text-[12.5px] text-(--ice-3) transition-colors hover:bg-(--hov)"
              >
                انصراف
              </button>
            </div>
          </div>
        </div>
      )}

      <div className="mb-4.5 rounded-(--r-lg) border border-(--edge) bg-(--pane) p-5">
        <div className="mb-2 text-[12.5px] font-semibold text-(--ice-2)">بازگشت دستی</div>
        <div className="mb-3 text-[11.5px] text-(--ice-3)">
          بازگشت ایمیج آسان است، بازگشت مهاجرت دیتابیس نیست — اگر نسخهٔ فعلی ستونی حذف یا داده‌ای تبدیل کرده باشد، بازگشت ایمیج به‌تنهایی کافی نیست.
        </div>
        <div className="flex gap-2">
          <input
            value={rollbackImageTag}
            onChange={(e) => setRollbackImageTag(e.target.value)}
            placeholder="برچسب ایمیج برای بازگشت (مثلاً registry/aqsat-api:1.4.2)"
            className="flex-1 rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[12.5px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
          />
          <button
            type="button"
            disabled={busy}
            onClick={rollback}
            className="rounded-(--r) border border-(--ember) px-4 py-2 text-[12.5px] font-semibold text-(--ember) transition-colors hover:bg-(--ember)/10 disabled:cursor-not-allowed disabled:opacity-50"
          >
            بازگشت
          </button>
        </div>
      </div>

      <div>
        <div className="mb-2 text-[12.5px] font-semibold text-(--ice-2)">تاریخچهٔ به‌روزرسانی‌ها</div>
        {history === null ? (
          <div className="text-[12.5px] text-(--ice-3)">در حال بارگذاری…</div>
        ) : history.length === 0 ? (
          <EmptyState
            icon={ClockIcon}
            title="هیچ به‌روزرسانی‌ای ثبت نشده"
            description="هنوز به‌روزرسانی‌ای روی این سامانه اجرا نشده است."
          />
        ) : (
          <Table>
            <thead>
              <tr>
                {["نسخه", "توسط", "شروع", "وضعیت", ""].map((h) => (
                  <Th key={h}>{h}</Th>
                ))}
              </tr>
            </thead>
            <tbody>
              {history.map((run) => (
                <Tr key={run.id}>
                  <Td className="py-2.5 font-semibold">
                    {run.fromVersion} ← {run.toVersion}
                  </Td>
                  <Td className="py-2.5 text-(--ice-3)">{run.startedByFullName}</Td>
                  <Td className="py-2.5 !text-[12.5px] text-(--ice-3)">{toJalaliDateTimeDisplay(run.startedAt)}</Td>
                  <Td className="py-2.5">{STATUS_LABEL[run.status] ?? run.status}</Td>
                  <Td className="py-2.5">
                    {(run.status === "Failed" || run.status === "RolledBack") && (
                      <button
                        type="button"
                        onClick={() => copyReport(run)}
                        className="rounded-(--r) border border-(--edge-2) px-2 py-1 text-[10.5px] text-(--ice-3) transition-colors hover:bg-(--hov)"
                      >
                        کپی گزارش
                      </button>
                    )}
                  </Td>
                </Tr>
              ))}
            </tbody>
          </Table>
        )}
      </div>
    </div>
  );
}
