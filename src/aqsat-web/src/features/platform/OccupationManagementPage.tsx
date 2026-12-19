import { useEffect, useState } from "react";
import { api, ApiError } from "../../lib/api";
import { fa } from "../../lib/persian";
import { ErrorBanner } from "../../components/ErrorState";

interface OccupationDto {
  id: string;
  title: string;
  classTier: number | null;
  sortOrder: number;
  isActive: boolean;
}

export function OccupationManagementPage() {
  const [occupations, setOccupations] = useState<OccupationDto[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const [editingId, setEditingId] = useState<string | null>(null);
  const [title, setTitle] = useState("");
  const [classTier, setClassTier] = useState("");
  const [sortOrder, setSortOrder] = useState("0");

  function reload() {
    api
      .get<OccupationDto[]>("/platform/occupations")
      .then(setOccupations)
      .catch((err) => setError(err instanceof ApiError ? err.message : "خطا در بارگذاری مشاغل"));
  }

  useEffect(() => {
    reload();
  }, []);

  function startCreate() {
    setEditingId("new");
    setTitle("");
    setClassTier("");
    setSortOrder("0");
    setError(null);
  }

  function startEdit(o: OccupationDto) {
    setEditingId(o.id);
    setTitle(o.title);
    setClassTier(o.classTier === null ? "" : String(o.classTier));
    setSortOrder(String(o.sortOrder));
    setError(null);
  }

  function cancel() {
    setEditingId(null);
  }

  async function save() {
    if (!title.trim()) {
      setError("عنوان شغل الزامی است.");
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const body = {
        title: title.trim(),
        classTier: classTier === "" ? null : Number(classTier),
        sortOrder: Number(sortOrder) || 0,
      };
      if (editingId === "new") {
        await api.post("/platform/occupations", body);
      } else {
        await api.put(`/platform/occupations/${editingId}`, body);
      }
      setEditingId(null);
      reload();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "ذخیرهٔ شغل ناموفق بود.");
    } finally {
      setBusy(false);
    }
  }

  async function toggleActive(o: OccupationDto) {
    setError(null);
    try {
      await api.put(`/platform/occupations/${o.id}/toggle-active`, {});
      reload();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "تغییر وضعیت ناموفق بود.");
    }
  }

  return (
    <div>
      <h2 className="mb-1 text-xl font-extrabold tracking-tight text-(--ice)">طبقه‌بندی مشاغل</h2>
      <div className="mb-4.5 text-[12.5px] text-(--ice-3)">
        این فهرست بین تمام نمایندگی‌ها مشترک است و طبقهٔ شغلی رسمی برای بیمه‌های مسئولیت/حوادث/آتش‌سوزی را مشخص می‌کند
      </div>

      <ErrorBanner message={error} className="mb-4.5 text-[12.5px]" />

      {editingId ? (
        <div className="mb-4.5 rounded-(--r-lg) border border-(--edge) bg-(--pane) p-5">
          <div className="mb-3 text-[12.5px] font-semibold text-(--ice-2)">{editingId === "new" ? "شغل جدید" : "ویرایش شغل"}</div>
          <div className="mb-3 flex flex-wrap gap-3">
            <input
              value={title}
              onChange={(e) => setTitle(e.target.value)}
              placeholder="عنوان شغل *"
              className="w-full max-w-sm rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[13.5px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
            />
            <select
              value={classTier}
              onChange={(e) => setClassTier(e.target.value)}
              className="rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[13.5px] text-(--ice) outline-none focus:border-(--mint)"
            >
              <option value="">بدون طبقه</option>
              {Array.from({ length: 8 }, (_, i) => i + 1).map((tier) => (
                <option key={tier} value={tier}>
                  طبقهٔ {fa(tier)}
                </option>
              ))}
            </select>
            <input
              value={sortOrder}
              onChange={(e) => setSortOrder(e.target.value)}
              placeholder="ترتیب نمایش"
              inputMode="numeric"
              className="w-32 rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[13.5px] text-(--ice) outline-none focus:border-(--mint)"
            />
          </div>
          <div className="flex gap-2">
            <button
              type="button"
              onClick={save}
              disabled={busy}
              className="rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105 disabled:cursor-not-allowed disabled:opacity-50"
            >
              ذخیره
            </button>
            <button
              type="button"
              onClick={cancel}
              className="rounded-(--r) border border-(--edge-2) px-4 py-2 text-[12.5px] text-(--ice-3) transition-colors hover:bg-(--hov)"
            >
              انصراف
            </button>
          </div>
        </div>
      ) : (
        <button
          type="button"
          onClick={startCreate}
          className="mb-4.5 rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105"
        >
          شغل جدید
        </button>
      )}

      {occupations === null ? (
        <div className="text-[12.5px] text-(--ice-3)">در حال بارگذاری…</div>
      ) : (
        <div className="space-y-2">
          {occupations.map((o) => (
            <div key={o.id} className="flex items-center justify-between rounded-(--r-lg) border border-(--edge) bg-(--pane) p-4">
              <div>
                <div className="flex items-center gap-2">
                  <b className="text-[13.5px] text-(--ice)">{o.title}</b>
                  {!o.isActive && (
                    <span className="rounded-full bg-(--ember)/13 px-2 py-0.5 text-[10.5px] font-semibold text-(--ember)">غیرفعال</span>
                  )}
                </div>
                <div className="mt-1 text-[11.5px] text-(--ice-3)">
                  {o.classTier === null ? "بدون طبقه" : `طبقهٔ ${fa(o.classTier)}`} · ترتیب {fa(o.sortOrder)}
                </div>
              </div>
              <div className="flex gap-2">
                <button
                  type="button"
                  onClick={() => startEdit(o)}
                  className="rounded-(--r) border border-(--edge-2) px-2.5 py-1 text-[11.5px] text-(--ice-2) transition-colors hover:bg-(--hov)"
                >
                  ویرایش
                </button>
                <button
                  type="button"
                  onClick={() => toggleActive(o)}
                  className="rounded-(--r) border border-(--edge-2) px-2.5 py-1 text-[11.5px] text-(--ice-2) transition-colors hover:bg-(--hov)"
                >
                  {o.isActive ? "غیرفعال‌سازی" : "فعال‌سازی"}
                </button>
              </div>
            </div>
          ))}
        </div>
      )}
    </div>
  );
}
