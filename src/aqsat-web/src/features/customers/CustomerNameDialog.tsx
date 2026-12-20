import { useEffect, useState } from "react";
import { FormDialog } from "../../components/FormDialog";
import { FormGrid } from "../../components/FormGrid";
import { api, ApiError } from "../../lib/api";

export interface CustomerNameDto {
  customerId: string;
  fullName: string;
  firstName: string | null;
  lastName: string | null;
}

interface CustomerNameDialogProps {
  open: boolean;
  customerId: string;
  fullName: string;
  firstName?: string | null;
  lastName?: string | null;
  onOpenChange: (open: boolean) => void;
  onSaved: (dto: CustomerNameDto) => void;
}

/** Imported rows predate the first/last split, so the dialog falls back to a split of FullName
 * instead of showing two empty boxes. */
function fallbackParts(fullName: string) {
  const parts = fullName.trim().split(/\s+/).filter(Boolean);
  if (parts.length === 0) return { firstName: "", lastName: "" };
  if (parts.length === 1) return { firstName: parts[0], lastName: "" };
  return { firstName: parts[0], lastName: parts.slice(1).join(" ") };
}

export function CustomerNameDialog({
  open,
  customerId,
  fullName,
  firstName,
  lastName,
  onOpenChange,
  onSaved,
}: CustomerNameDialogProps) {
  const [firstInput, setFirstInput] = useState("");
  const [lastInput, setLastInput] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);

  useEffect(() => {
    if (!open) return;
    const fallback = fallbackParts(fullName);
    setFirstInput(firstName?.trim() || fallback.firstName);
    setLastInput(lastName?.trim() || fallback.lastName);
    setError(null);
  }, [open, customerId, fullName, firstName, lastName]);

  async function save() {
    const trimmedFirst = firstInput.trim();
    const trimmedLast = lastInput.trim();
    if (!trimmedFirst || !trimmedLast) {
      setError("نام و نام خانوادگی را کامل وارد کنید.");
      return;
    }

    setSaving(true);
    setError(null);
    try {
      const updated = await api.put<CustomerNameDto>(`/customers/${customerId}/name`, {
        firstName: trimmedFirst,
        lastName: trimmedLast,
      });
      onSaved(updated);
      onOpenChange(false);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "ذخیره نام مشتری انجام نشد.");
    } finally {
      setSaving(false);
    }
  }

  return (
    <FormDialog
      open={open}
      onOpenChange={onOpenChange}
      title="ویرایش نام مشتری"
      description="نام جدید در پرونده، صورتحساب، لیست مشتریان و پیامکهای بعدی نمایش داده میشود."
      size="md"
      busy={saving}
      stacked
      onSubmit={save}
      footer={
        <>
          <button
            type="button"
            onClick={() => onOpenChange(false)}
            disabled={saving}
            className="rounded-(--r) border border-(--edge-2) px-4 py-2 text-[12.5px] font-semibold text-(--ice-2) disabled:opacity-50"
          >
            انصراف
          </button>
          <button
            type="submit"
            disabled={saving || !firstInput.trim() || !lastInput.trim()}
            className="rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) disabled:cursor-not-allowed disabled:opacity-50"
          >
            {saving ? "در حال ذخیره…" : "ذخیره"}
          </button>
        </>
      }
    >
      <FormGrid cols={2} className="mt-3.5">
        <label className="block">
          <span className="mb-1 block text-[11.5px] font-semibold text-(--ice-2)">نام</span>
          <input
            value={firstInput}
            onChange={(e) => setFirstInput(e.target.value)}
            maxLength={60}
            autoFocus
            className="w-full rounded-(--r) border border-(--edge-2) bg-(--pane) px-3 py-2 text-[13px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
          />
        </label>
        <label className="block">
          <span className="mb-1 block text-[11.5px] font-semibold text-(--ice-2)">نام خانوادگی</span>
          <input
            value={lastInput}
            onChange={(e) => setLastInput(e.target.value)}
            maxLength={80}
            className="w-full rounded-(--r) border border-(--edge-2) bg-(--pane) px-3 py-2 text-[13px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
          />
        </label>
      </FormGrid>

      {error && (
        <div className="mt-3 rounded-(--r) border border-(--ember)/30 bg-(--ember)/10 px-3 py-2 text-[12px] text-(--ember)">
          {error}
        </div>
      )}
    </FormDialog>
  );
}
