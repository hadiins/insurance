import { useEffect, useState } from "react";
import { api, ApiError } from "../../lib/api";
import { ErrorBanner } from "../../components/ErrorState";
import { Field, INPUT_CLASS } from "../../components/form";
import { JalaliDateField } from "../../components/JalaliDateField";
import { EMPTY_PLATE, PlateField, type PlateParts } from "./PlateField";
import { normalizeVehicleManufactureYear } from "../../lib/persian";
import { FormDialog } from "../../components/FormDialog";
import { FormGrid, FormRow } from "../../components/FormGrid";

export interface InsuranceLineOption {
  id: string;
  nameFa: string;
  requiresVehicle: boolean;
  requiresProperty: boolean;
  requiresOccupation: boolean;
}

export interface PolicyVehicleDetails {
  plateType: number;
  plateTwoDigit: string | null;
  plateLetter: string | null;
  plateThreeDigit: string | null;
  plateIranCode: string | null;
  plate: string | null;
  vin: string | null;
  chassis: string | null;
  make: string | null;
  model: string | null;
  year: number | null;
  engineNumber: string | null;
  vehicleType: string | null;
  manufactureYear: number | null;
}

export interface PolicyPropertyDetails {
  address: string | null;
  postalCode: string | null;
  type: string | null;
  value: number | null;
  occupationId: string | null;
  occupationTitle: string | null;
}

interface OccupationOption {
  id: string;
  title: string;
}

/** «اصلاح اطلاعات بیمهنامه» — تاریخ ثبت/شروع/پایان، خط بیمه و مشخصات خودرو/ملک، فقط تا پیش از
 * ثبت هر پرداخت. سرور مالیات و اقساط باز را از نو حساب میکند و قبل/بعد را با دلیل در تاریخچه
 * مینویسد. */
export function PolicyInfoCorrectionDialog({
  policyId,
  policyNumber,
  issueDate,
  startDate,
  endDate,
  insuranceLineId,
  requiresVehicle,
  requiresProperty,
  requiresOccupation,
  vehicle,
  property,
  onClose,
  onSaved,
}: {
  policyId: string;
  policyNumber: string;
  issueDate: string;
  startDate: string;
  endDate: string;
  insuranceLineId: string | null;
  requiresVehicle: boolean;
  requiresProperty: boolean;
  requiresOccupation: boolean;
  vehicle: PolicyVehicleDetails | null;
  property: PolicyPropertyDetails | null;
  onClose: () => void;
  onSaved: () => void;
}) {
  const [lines, setLines] = useState<InsuranceLineOption[] | null>(null);
  const [occupations, setOccupations] = useState<OccupationOption[]>([]);
  const [issue, setIssue] = useState(issueDate);
  const [start, setStart] = useState(startDate);
  const [end, setEnd] = useState(endDate);
  const [lineId, setLineId] = useState(insuranceLineId ?? "");
  const hasStructuredPlate = Boolean(
    vehicle && (vehicle.plateTwoDigit || vehicle.plateLetter || vehicle.plateThreeDigit || vehicle.plateIranCode),
  );
  const [legacyMode] = useState(() => Boolean(vehicle?.plate) && !hasStructuredPlate);
  const [legacyPlate, setLegacyPlate] = useState(() => (legacyMode ? (vehicle?.plate ?? "") : ""));
  const [plate, setPlate] = useState<PlateParts>(() =>
    vehicle
      ? {
          plateType: vehicle.plateType || 1,
          twoDigit: vehicle.plateTwoDigit ?? "",
          letter: vehicle.plateLetter ?? "",
          threeDigit: vehicle.plateThreeDigit ?? "",
          iranCode: vehicle.plateIranCode ?? "",
        }
      : EMPTY_PLATE,
  );
  const [vin, setVin] = useState(vehicle?.vin ?? "");
  const [chassis, setChassis] = useState(vehicle?.chassis ?? "");
  const [engineNumber, setEngineNumber] = useState(vehicle?.engineNumber ?? "");
  const [vehicleType, setVehicleType] = useState(vehicle?.vehicleType ?? "");
  const [manufactureYear, setManufactureYear] = useState(
    vehicle?.manufactureYear != null ? String(vehicle.manufactureYear) : "",
  );
  const [address, setAddress] = useState(property?.address ?? "");
  const [postalCode, setPostalCode] = useState(property?.postalCode ?? "");
  const [occupationId, setOccupationId] = useState(property?.occupationId ?? "");
  const [reason, setReason] = useState("");
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);

  useEffect(() => {
    api
      .get<InsuranceLineOption[]>("/insurance-lines")
      .then(setLines)
      .catch((err) => {
        setLines([]);
        setLoadError(err instanceof ApiError ? err.message : "خطا در بارگذاری رشتههای بیمه");
      });
    api
      .get<OccupationOption[]>("/occupations")
      .then(setOccupations)
      .catch(() => setOccupations([]));
  }, []);

  const selectedLine = lines?.find((l) => l.id === lineId);
  const lineRequiresVehicle = selectedLine?.requiresVehicle ?? requiresVehicle;
  const lineRequiresProperty = selectedLine?.requiresProperty ?? requiresProperty;
  const lineRequiresOccupation = selectedLine?.requiresOccupation ?? requiresOccupation;

  async function save() {
    if (!reason.trim()) {
      setError("دلیل اصلاح اطلاعات را وارد کنید.");
      return;
    }
    if (!lineId) {
      setError("رشتهٔ بیمه را انتخاب کنید.");
      return;
    }
    const yearText = manufactureYear.trim();
    const yearNumber = yearText ? normalizeVehicleManufactureYear(yearText) : null;
    if (yearText && Number.isNaN(yearNumber ?? Number.NaN)) {
      setError("سال ساخت خودرو معتبر نیست؛ سال شمسی یا میلادی وارد کنید.");
      return;
    }

    setSaving(true);
    setError(null);
    try {
      await api.put(`/policies/${policyId}/info`, {
        issueDate: issue,
        startDate: start,
        endDate: end,
        insuranceLineId: lineId,
        vehicle: lineRequiresVehicle
          ? {
              plate: legacyMode ? legacyPlate.trim() || null : null,
              vin: vin.trim() || null,
              chassis: chassis.trim() || null,
              make: vehicle?.make ?? null,
              model: vehicle?.model ?? null,
              year: vehicle?.year ?? null,
              plateType: legacyMode ? 1 : plate.plateType,
              plateTwoDigit: legacyMode ? null : plate.twoDigit || null,
              plateLetter: legacyMode ? null : plate.letter || null,
              plateThreeDigit: legacyMode ? null : plate.threeDigit || null,
              plateIranCode: legacyMode ? null : plate.iranCode || null,
              engineNumber: engineNumber.trim() || null,
              vehicleType: vehicleType.trim() || null,
              manufactureYear: yearNumber,
            }
          : null,
        property: lineRequiresProperty
          ? {
              address: address.trim(),
              postalCode: postalCode.trim() || null,
              type: property?.type ?? null,
              value: property?.value ?? null,
              occupationId: lineRequiresOccupation ? occupationId || null : null,
            }
          : null,
        reason: reason.trim(),
      });
      onSaved();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "اصلاح اطلاعات بیمهنامه ناموفق بود.");
    } finally {
      setSaving(false);
    }
  }

  return (
    <FormDialog
      onOpenChange={(open) => !open && onClose()}
      title="اصلاح اطلاعات بیمهنامه"
      description={`تاریخ ثبت، شروع و پایان، خط بیمه و مشخصات خودرو یا ملک را اصلاح کنید. مالیات و اقساط باز از نو محاسبه میشوند و تغییر با دلیل و مقدار قبلی و جدید در تاریخچهٔ پرونده ${policyNumber} میماند. این اصلاح فقط تا پیش از ثبت هر پرداختی ممکن است.`}
      size="lg"
      busy={saving}
      footer={
        <>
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
            disabled={saving || lines === null || !reason.trim() || !lineId || !issue || !start || !end}
            className="rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) disabled:cursor-not-allowed disabled:opacity-50"
          >
            {saving ? "در حال ذخیره…" : "ذخیره"}
          </button>
        </>
      }
    >
      <FormGrid cols={3}>
        <Field label="تاریخ ثبت" required>
          <JalaliDateField value={issue} onChange={setIssue} />
        </Field>
        <Field label="تاریخ شروع" required>
          <JalaliDateField value={start} onChange={setStart} />
        </Field>
        <Field label="تاریخ پایان" required>
          <JalaliDateField value={end} onChange={setEnd} />
        </Field>
        <FormRow>
          <Field label="خط بیمه" required>
            <select
              value={lineId}
              onChange={(e) => setLineId(e.target.value)}
              disabled={lines === null}
              className={`${INPUT_CLASS} disabled:opacity-60`}
            >
              {lines === null && <option value="">در حال بارگذاری…</option>}
              {lines?.map((l) => (
                <option key={l.id} value={l.id}>
                  {l.nameFa}
                </option>
              ))}
            </select>
          </Field>
        </FormRow>
      </FormGrid>

      {lineRequiresVehicle && (
        <div className="mt-4 rounded-(--r-lg) border border-(--edge-2) bg-(--pane)/40 p-3.5">
          <div className="mb-2.5 text-[12px] font-semibold text-(--ice-2)">مشخصات خودرو</div>
          {legacyMode ? (
            <Field label="پلاک (ثبت قدیمی با متن آزاد)">
              <input
                value={legacyPlate}
                onChange={(e) => setLegacyPlate(e.target.value)}
                className={INPUT_CLASS}
                placeholder="پلاک خودرو"
              />
            </Field>
          ) : (
            <PlateField value={plate} onChange={setPlate} required />
          )}
          <FormGrid cols={2} className="mt-3">
            <Field label="نوع خودرو">
              <input value={vehicleType} onChange={(e) => setVehicleType(e.target.value)} className={INPUT_CLASS} placeholder="مثلاً پژو ۲۰۶" />
            </Field>
            <Field label="سال ساخت">
              <input
                value={manufactureYear}
                onChange={(e) => setManufactureYear(e.target.value)}
                className={`${INPUT_CLASS} tabular-nums`}
                placeholder="۱۴۰۲ یا 2023"
              />
            </Field>
            <Field label="شمارهٔ شاسی">
              <input value={chassis} onChange={(e) => setChassis(e.target.value)} className={INPUT_CLASS} dir="ltr" />
            </Field>
            <Field label="شمارهٔ موتور">
              <input value={engineNumber} onChange={(e) => setEngineNumber(e.target.value)} className={INPUT_CLASS} dir="ltr" />
            </Field>
            <FormRow>
              <Field label="VIN">
                <input value={vin} onChange={(e) => setVin(e.target.value)} className={INPUT_CLASS} dir="ltr" />
              </Field>
            </FormRow>
          </FormGrid>
        </div>
      )}

      {lineRequiresProperty && (
        <div className="mt-4 rounded-(--r-lg) border border-(--edge-2) bg-(--pane)/40 p-3.5">
          <div className="mb-2.5 text-[12px] font-semibold text-(--ice-2)">مشخصات ملک</div>
          <FormGrid cols={2}>
            <FormRow>
              <Field label="آدرس ملک" required>
                <textarea value={address} onChange={(e) => setAddress(e.target.value)} rows={2} className={INPUT_CLASS} maxLength={400} />
              </Field>
            </FormRow>
            <Field label="کد پستی ملک">
              <input value={postalCode} onChange={(e) => setPostalCode(e.target.value)} className={`${INPUT_CLASS} tabular-nums`} maxLength={10} dir="ltr" />
            </Field>
            {lineRequiresOccupation && (
              <Field label="شغل بیمهشده" required>
                <select value={occupationId} onChange={(e) => setOccupationId(e.target.value)} className={INPUT_CLASS}>
                  <option value="">انتخاب کنید</option>
                  {occupations.map((o) => (
                    <option key={o.id} value={o.id}>
                      {o.title}
                    </option>
                  ))}
                </select>
              </Field>
            )}
          </FormGrid>
        </div>
      )}

      <textarea
        value={reason}
        onChange={(e) => setReason(e.target.value)}
        rows={2}
        maxLength={200}
        placeholder="دلیل اصلاح (الزامی) — مثلاً: تاریخ ثبت و شروع به اشتباه امروز وارد شده"
        className="mt-3 w-full rounded-(--r) border border-(--edge-2) bg-(--pane) px-3 py-2 text-[13px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
      />
      <ErrorBanner message={loadError ?? error} className="mt-3 text-[12px]" />
    </FormDialog>
  );
}
