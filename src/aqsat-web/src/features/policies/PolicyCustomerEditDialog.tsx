import { useState } from "react";
import * as Dialog from "@radix-ui/react-dialog";
import { api, ApiError } from "../../lib/api";
import { ErrorBanner } from "../../components/ErrorState";
import { Field, INPUT_CLASS } from "../../components/form";

export interface PolicyCustomerContact {
  customerId: string;
  fullName: string;
  firstName: string | null;
  lastName: string | null;
  mobile: string | null;
  emergencyMobile: string | null;
  address: string | null;
  postalCode: string | null;
}

/** ویرایش اطلاعات مشتری از داخل پروندهٔ بیمه‌نامه — مشتری بین همهٔ بیمه‌نامه‌هایش مشترک است،
 * پس تغییر روی پروندهٔ همهٔ آن‌ها اثر می‌گذارد و در تاریخچهٔ همه ثبت می‌شود. */
export function PolicyCustomerEditDialog({
  policyId,
  policyNumber,
  contact,
  onClose,
  onSaved,
}: {
  policyId: string;
  policyNumber: string;
  contact: PolicyCustomerContact;
  onClose: () => void;
  onSaved: () => void;
}) {
  const [firstName, setFirstName] = useState(contact.firstName ?? contact.fullName);
  const [lastName, setLastName] = useState(contact.lastName ?? "");
  const [mobile, setMobile] = useState(contact.mobile ?? "");
  const [emergency, setEmergency] = useState(contact.emergencyMobile ?? "");
  const [address, setAddress] = useState(contact.address ?? "");
  const [postalCode, setPostalCode] = useState(contact.postalCode ?? "");
  const [reason, setReason] = useState("");
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function save() {
    if (!reason.trim()) {
      setError("دلیل ویرایش اطلاعات مشتری را وارد کنید.");
      return;
    }
    setSaving(true);
    setError(null);
    try {
      await api.put(`/policies/${policyId}/customer`, {
        firstName: firstName.trim(),
        lastName: lastName.trim(),
        mobile: mobile.trim(),
        emergencyMobile: emergency.trim() || null,
        address: address.trim() || null,
        postalCode: postalCode.trim() || null,
        reason: reason.trim(),
      });
      onSaved();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "ویرایش اطلاعات مشتری ناموفق بود.");
    } finally {
      setSaving(false);
    }
  }

  return (
    <Dialog.Root open onOpenChange={(open) => !open && !saving && onClose()}>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-[60] bg-black/55" />
        <Dialog.Content className="fixed inset-0 z-[60] overflow-y-auto">
          <div className="grid min-h-full place-items-center p-5">
            <div className="w-full max-w-[560px] rounded-(--r-lg) border border-(--edge-2) bg-(--slate) p-5.5 shadow-[var(--sh)]">
              <Dialog.Title className="mb-1.5 text-[15px] font-bold text-(--ice)">
                ویرایش اطلاعات مشتری
              </Dialog.Title>
              <Dialog.Description className="text-[13px] leading-relaxed text-(--ice-2)">
                اطلاعات مشتری بین همهٔ بیمه‌نامه‌هایش مشترک است؛ اصلاح روی پروندهٔ همهٔ آن‌ها اعمال
                می‌شود. تغییر نام، موبایل، موبایل اضطراری، آدرس و کد پستی با ذکر دلیل و ثبت مقادیر
                قبلی و جدید در تاریخچه نگه داشته می‌شود
                {policyNumber ? ` (${policyNumber})` : ""}.
              </Dialog.Description>

              <div className="mt-3.5 grid gap-3 sm:grid-cols-2">
                <Field label="نام" required>
                  <input value={firstName} onChange={(e) => setFirstName(e.target.value)} className={INPUT_CLASS} maxLength={60} />
                </Field>
                <Field label="نام خانوادگی" required>
                  <input value={lastName} onChange={(e) => setLastName(e.target.value)} className={INPUT_CLASS} maxLength={80} />
                </Field>
                <Field label="موبایل" required>
                  <input
                    value={mobile}
                    onChange={(e) => setMobile(e.target.value)}
                    className={`${INPUT_CLASS} tabular-nums`}
                    maxLength={15}
                    placeholder="09xxxxxxxxx"
                    dir="ltr"
                  />
                </Field>
                <Field label="موبایل اضطراری">
                  <input
                    value={emergency}
                    onChange={(e) => setEmergency(e.target.value)}
                    className={`${INPUT_CLASS} tabular-nums`}
                    maxLength={15}
                    placeholder="اختیاری"
                    dir="ltr"
                  />
                </Field>
                <Field label="کد پستی">
                  <input
                    value={postalCode}
                    onChange={(e) => setPostalCode(e.target.value)}
                    className={`${INPUT_CLASS} tabular-nums`}
                    maxLength={10}
                    placeholder="۱۰ رقم"
                    dir="ltr"
                  />
                </Field>
                <div className="sm:col-span-2">
                  <Field label="آدرس">
                    <textarea
                      value={address}
                      onChange={(e) => setAddress(e.target.value)}
                      rows={2}
                      maxLength={400}
                      className={INPUT_CLASS}
                    />
                  </Field>
                </div>
              </div>

              <textarea
                value={reason}
                onChange={(e) => setReason(e.target.value)}
                rows={2}
                maxLength={200}
                placeholder="دلیل ویرایش (الزامی) — مثلاً: اشتباه در شمارهٔ همراه مشتری"
                className="mt-3 w-full rounded-(--r) border border-(--edge-2) bg-(--pane) px-3 py-2 text-[13px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
              />
              <ErrorBanner message={error} className="mt-3 text-[12px]" />
              <div className="mt-5 flex justify-end gap-2">
                <button
                  type="button"
                  onClick={onClose}
                  disabled={saving}
                  className="rounded-(--r) border border-(--edge-2) px-4 py-2 text-[12.5px] font-semibold text-(--ice-2) disabled:opacity-50"
                >
                  انصراف
                </button>
                <button
                  type="button"
                  onClick={() => void save()}
                  disabled={saving || !reason.trim() || !firstName.trim() || !lastName.trim() || !mobile.trim()}
                  className="rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) disabled:cursor-not-allowed disabled:opacity-50"
                >
                  {saving ? "در حال ذخیره…" : "ذخیره"}
                </button>
              </div>
            </div>
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}
