/*
 * Shared form primitives — the single home of the control class strings that were
 * copy-pasted inline (and re-declared locally as INPUT_CLASS / BTN_*) across pages.
 * Two sizes: the default (forms, dialogs) and the -SM variants (dense rows, toolbars).
 * Tailwind picks these up from source text like any literal, so composing
 * `className={`${INPUT_CLASS} mb-3`}` keeps working.
 */

const inputBase =
  "w-full rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30";

export const INPUT_CLASS = `${inputBase} text-[13.5px]`;
export const INPUT_CLASS_SM = `${inputBase} text-[12.5px]`;

/* Same look without w-full — for controls that size themselves inside a flex row
 * or grid cell instead of stretching. */
export const INPUT_INLINE_SM =
  "rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[12.5px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30";

/* Compact filter select above list tables. No w-full — it sizes itself inside the
 * filter row. */
export const FILTER_SELECT =
  "rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-1.5 text-[12.5px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30";

export const BTN_PRIMARY =
  "rounded-(--r) border border-(--mint) bg-(--mint) px-4 py-2 text-[12.5px] font-semibold text-(--on-mint) shadow-[var(--gl-mint)] transition-colors hover:brightness-105 disabled:cursor-not-allowed disabled:opacity-50";

export const BTN_PRIMARY_SM =
  "rounded-(--r) border border-(--mint) bg-(--mint) px-3.5 py-1.5 text-[11.5px] font-semibold text-(--on-mint) transition-colors hover:brightness-105 disabled:cursor-not-allowed disabled:opacity-50";

export const BTN_SECONDARY =
  "rounded-(--r) border border-(--edge-2) bg-(--btn-bg) px-4 py-2 text-[12.5px] font-semibold text-(--ice-2) transition-colors hover:bg-(--btn-hov) hover:text-(--ice)";

export const BTN_SECONDARY_SM =
  "rounded-(--r) border border-(--edge-2) bg-(--btn-bg) px-3.5 py-1.5 text-[11.5px] font-semibold text-(--ice-2) transition-colors hover:bg-(--btn-hov) hover:text-(--ice) disabled:cursor-not-allowed disabled:opacity-50";

export const BTN_DANGER =
  "rounded-(--r) border border-(--ember)/60 bg-(--ember)/10 px-3.5 py-1.5 text-[11.5px] font-semibold text-(--ember) transition-colors hover:bg-(--ember)/20 disabled:cursor-not-allowed disabled:opacity-50";

/** The star that marks a field the user must fill in. Same look everywhere: one red asterisk
 * after the label text. It is decoration only — the browser and the server still do the real
 * required check. */
export const REQUIRED_MARK_CLASS = "text-(--ember)";

export function RequiredMark() {
  return <span className={REQUIRED_MARK_CLASS}> *</span>;
}

/** Standard labelled-control wrapper: the label styling every form field shares. */
export function Field({
  label,
  htmlFor,
  className = "",
  required = false,
  children,
}: {
  label: string;
  htmlFor?: string;
  className?: string;
  required?: boolean;
  children: React.ReactNode;
}) {
  return (
    <div className={className}>
      <label htmlFor={htmlFor} className="mb-1.5 block text-[11.5px] tracking-wider text-(--ice-3)">
        {label}
        {required && <RequiredMark />}
      </label>
      {children}
    </div>
  );
}

