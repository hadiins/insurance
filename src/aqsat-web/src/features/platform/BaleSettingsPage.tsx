import { useEffect, useState } from "react";
import { api, ApiError } from "../../lib/api";
import { ErrorBanner } from "../../components/ErrorState";

/** Mirrors PlatformBaleSettingsDto — the single platform-wide بله setting. One API deployment
 * serves every agency's بله bot (only the webhook TOKEN differs per agency, in each agency's own
 * "تنظیمات بله" page), so the public base URL is set once here instead of in appsettings.*.json. */
interface BaleSettingsDto {
  apiPublicBaseUrl: string | null;
  updatedAt: string | null;
}

export function BaleSettingsPage() {
  const [settings, setSettings] = useState<BaleSettingsDto | null>(null);
  const [baseUrl, setBaseUrl] = useState("");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    api
      .get<BaleSettingsDto>("/platform/bale/settings")
      .then((s) => {
        setSettings(s);
        setBaseUrl(s.apiPublicBaseUrl ?? "");
      })
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطای غیرمنتظره"));
  }, []);

  async function save() {
    setBusy(true);
    setError(null);
    setMessage(null);
    try {
      // Unlike a secret field (merchant id, API key), an empty value here is a real instruction —
      // it clears the override and falls back to configuration, since there is nothing to protect.
      const updated = await api.put<BaleSettingsDto>("/platform/bale/settings", {
        apiPublicBaseUrl: baseUrl.trim() === "" ? null : baseUrl.trim(),
      });
      setSettings(updated);
      setBaseUrl(updated.apiPublicBaseUrl ?? "");
      setMessage(
        updated.apiPublicBaseUrl
          ? "آدرس عمومی سرور ذخیره شد — همهٔ وبهوکهای بله از این پس از همین آدرس استفاده میکنند."
          : "آدرس عمومی سرور پاک شد — از تنظیمات استقرار (Bale:ApiPublicBaseUrl) استفاده خواهد شد.",
      );
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "خطای غیرمنتظره");
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="mx-auto max-w-3xl">
      <h1 className="mb-4.5 text-[20px] font-extrabold text-(--ice)">تنظیمات بله (پلتفرم)</h1>

      <ErrorBanner message={error} className="mb-4.5 text-[12.5px]" />
      {message && (
        <div className="mb-4.5 rounded-(--r) border border-(--mint)/30 bg-(--mint)/10 px-3 py-2 text-[12.5px] text-(--mint)">
          {message}
        </div>
      )}

      <div className="mb-4.5 rounded-(--r) border border-(--edge) bg-(--pane) px-3 py-2 text-[11.5px] leading-relaxed text-(--ice-3)">
        این آدرس، آدرس عمومی و قابلدسترسی از اینترنتِ همین سرور API است (نه آدرس فرانتاند) — بله برای
        هر وبهوک، درخواست را به <span className="font-semibold text-(--ice-2)">{"{این آدرس}/api/bale/webhook/{توکن نمایندگی}"}</span> ارسال
        میکند. چون یک استقرار API به همهٔ نمایندگیها سرویس میدهد، این مقدار یکبار و در همینجا تنظیم میشود؛
        با تغییر VPS یا هاست، فقط همین آدرس را بهروز کنید — نیازی به ویرایش appsettings.Production.json نیست.
        توکن وبهوک هر نمایندگی (بخش متغیر مسیر) جداگانه و در تنظیمات بله خودِ همان نمایندگی مدیریت میشود.
      </div>

      <div className="mb-4.5 rounded-(--r-lg) border border-(--edge) bg-(--pane) p-5">
        <div className="mb-1 text-[10.5px] tracking-[0.16em] text-(--ice-3)">وضعیت فعلی</div>
        {settings === null ? (
          <div className="text-[12.5px] text-(--ice-3)">در حال بارگذاری...</div>
        ) : (
          <>
            <div className="text-[15px] font-bold text-(--ice)">
              {settings.apiPublicBaseUrl ?? "تنظیم نشده — از تنظیمات استقرار استفاده میشود"}
            </div>
            {settings.updatedAt && (
              <div className="mt-1 text-[11.5px] text-(--ice-3)">
                آخرین تغییر: {new Date(settings.updatedAt).toLocaleString("fa-IR")}
              </div>
            )}
          </>
        )}
      </div>

      <div className="mb-4.5 rounded-(--r-lg) border border-(--edge) bg-(--pane) p-5">
        <div className="mb-3 text-[12.5px] font-semibold text-(--ice-2)">پیکربندی</div>

        <div className="mb-1 text-[12.5px] font-semibold text-(--ice-2)">آدرس عمومی سرور (Public Base URL)</div>
        <div className="mb-2 text-[11.5px] text-(--ice-3)">
          نشانی HTTPS که بله باید بتواند به آن برسد، مثلاً https://api.example.ir — بدون اسلش پایانی.
          خالی بگذارید و ذخیره کنید تا مقدار فعلی پاک شود و دوباره از تنظیمات استقرار خوانده شود.
        </div>
        <input
          value={baseUrl}
          onChange={(e) => setBaseUrl(e.target.value)}
          placeholder="https://api.example.ir"
          dir="ltr"
          className="mb-4 w-full rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[12.5px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
          autoComplete="off"
        />

        <button
          onClick={save}
          disabled={busy}
          className="rounded-(--r) bg-(--mint) px-4 py-2 text-[13px] font-semibold text-(--bg) disabled:opacity-50"
        >
          {busy ? "در حال ذخیره..." : "ذخیره"}
        </button>
      </div>
    </div>
  );
}
