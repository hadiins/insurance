import { useEffect, useState } from "react";
import { api, ApiError } from "../../lib/api";
import { fa } from "../../lib/persian";
import { ErrorBanner } from "../../components/ErrorState";
import { LockIcon } from "@phosphor-icons/react";

/** Mirrors AgencyBalePanelDto. ModuleEnabled is owner-controlled (owner decision 2026-12-18) — the
 * agency can fill in and keep a bot token regardless, but Enabled can never be turned on here until
 * the owner has sold/enabled the module for this agency. */
interface AgencyBalePanelDto {
  hasBotToken: boolean;
  botTokenMasked: string | null;
  enabled: boolean;
  webhookUrl: string | null;
  moduleEnabled: boolean;
}

export function AgencyBaleSettingsPage() {
  const [form, setForm] = useState<AgencyBalePanelDto | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);
  const [busy, setBusy] = useState(false);
  const [tokenInput, setTokenInput] = useState("");
  const [enabledInput, setEnabledInput] = useState(false);

  useEffect(() => {
    api
      .get<AgencyBalePanelDto>("/settings/agency/bale-panel")
      .then((p) => {
        setForm(p);
        setEnabledInput(p.enabled);
      })
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در بارگذاری تنظیمات"));
  }, []);

  async function save() {
    if (!form) return;
    setBusy(true);
    setError(null);
    setSaved(false);
    try {
      const updated = await api.put<AgencyBalePanelDto>("/settings/agency/bale-panel", {
        botToken: tokenInput.trim() || null,
        enabled: enabledInput,
      });
      setForm(updated);
      setEnabledInput(updated.enabled);
      setSaved(true);
      setTokenInput("");
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "ذخیرهٔ تنظیمات ناموفق بود.");
    } finally {
      setBusy(false);
    }
  }

  if (!form) {
    return (
      <div>
        <h2 className="mb-4 text-xl font-extrabold tracking-tight text-(--ice)">تنظیمات بله</h2>
        {error ? (
          <div className="rounded-(--r) border border-(--ember)/30 bg-(--ember)/10 px-3 py-2 text-[12.5px] text-(--ember)">{error}</div>
        ) : (
          <div className="text-[12.5px] text-(--ice-3)">در حال بارگذاری…</div>
        )}
      </div>
    );
  }

  return (
    <div className="mx-auto max-w-3xl">
      <h2 className="mb-1 text-xl font-extrabold tracking-tight text-(--ice)">
        تنظیمات <em className="font-extralight not-italic text-(--ice-2)">بله</em>
      </h2>
      <div className="mb-4.5 text-[12.5px] text-(--ice-3)">ربات اختصاصی این نمایندگی در پیامرسان بله</div>

      <ErrorBanner message={error} className="mb-4.5 text-[12.5px]" />
      {saved && (
        <div className="mb-4.5 rounded-(--r) border border-(--mint)/30 bg-(--mint)/10 px-3 py-2 text-[12.5px] text-(--mint)">تنظیمات ذخیره شد.</div>
      )}

      {!form.moduleEnabled && (
        <div className="mb-4.5 flex items-start gap-2 rounded-(--r) border border-(--edge) bg-(--pane) px-3 py-2 text-[11.5px] leading-relaxed text-(--ice-3)">
          <LockIcon size={14} className="mt-0.5 shrink-0" />
          <span>
            این ماژول هنوز برای نمایندگی شما توسط مالک پلتفرم فعال نشده است. میتوانید توکن ربات را ذخیره کنید، اما تا پیش از فعالسازی توسط
            مالک، ارسال و دریافت پیام از طریق بله ممکن نیست.
          </span>
        </div>
      )}

      <div className="mb-4.5 rounded-(--r-lg) border border-(--edge) bg-(--pane) p-5">
        <div className="mb-1 text-[12.5px] font-semibold text-(--ice-2)">توکن ربات بله</div>
        <div className="mb-2 text-[11.5px] text-(--ice-3)">
          توکن صادرشده توسط BotFather@ بله برای ربات اختصاصی این نمایندگی. برای حفظ مقدار فعلی خالی بگذارید؛ پس از ذخیره هرگز کامل نمایش داده نمیشود.
        </div>
        {form.hasBotToken ? (
          <div className="space-y-1.5">
            <div className="rounded-(--r) border border-(--edge-2) bg-(--fld)/50 px-3 py-2 text-[13.5px] text-(--ice-3)" dir="ltr">
              {form.botTokenMasked ?? "—"}
            </div>
            <input
              value={tokenInput}
              onChange={(e) => setTokenInput(e.target.value)}
              placeholder="برای تغییر، توکن جدید را وارد کنید (خالی = بدون تغییر)"
              dir="ltr"
              className={inputClass}
            />
          </div>
        ) : (
          <input
            value={tokenInput}
            onChange={(e) => setTokenInput(e.target.value)}
            placeholder="هنوز توکنی ثبت نشده"
            dir="ltr"
            className={inputClass}
          />
        )}
      </div>

      <div className="mb-4.5 rounded-(--r-lg) border border-(--edge) bg-(--pane) p-5">
        <label className="flex cursor-pointer items-center gap-2.5">
          <input
            type="checkbox"
            checked={enabledInput}
            disabled={!form.moduleEnabled && !enabledInput}
            onChange={(e) => { setEnabledInput(e.target.checked); setSaved(false); }}
            className="h-4 w-4 accent-(--mint) disabled:cursor-not-allowed disabled:opacity-50"
          />
          <span className="text-[13.5px] text-(--ice)">دریافت و ارسال پیام از طریق بله فعال است</span>
        </label>

        {form.webhookUrl && (
          <div className="mt-3 border-t border-(--edge) pt-3">
            <div className="mb-1 text-[12.5px] font-semibold text-(--ice-2)">نشانی وبهوک</div>
            <div className="mb-2 text-[11.5px] text-(--ice-3)">این نشانی را در تنظیمات ربات (setWebhook) ثبت کنید.</div>
            <div className="rounded-(--r) border border-(--edge-2) bg-(--fld)/50 px-3 py-2 text-[12.5px] text-(--ice-3)" dir="ltr">
              {form.webhookUrl}
            </div>
          </div>
        )}
      </div>

      <button
        type="button"
        disabled={busy}
        onClick={save}
        className="rounded-(--r) border border-(--mint) bg-(--mint) px-5 py-2.5 text-[13.5px] font-semibold text-(--on-mint) shadow-[var(--gl-mint)] transition-colors hover:brightness-105 disabled:cursor-not-allowed disabled:opacity-50"
      >
        {busy ? "در حال ذخیره…" : "ذخیرهٔ تنظیمات"}
      </button>
    </div>
  );
}

const inputClass =
  "w-full rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[13.5px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30";
