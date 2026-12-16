import { useCallback } from "react";

/// کلید Enter در فرم‌های پرورودی (AGENTS.md §1.4): به‌جای پرش با Tab روی دکمه‌ها و آیکون‌ها،
/// Enter فیلد فعلی را تایید می‌کند و به فیلد بعدی می‌رود تا کاربر دستش را از بخش عددی کیبورد
/// برندارد. قواعد عمدی این هوک:
/// - فقط `input` متنی/عددی مبدا است. `select` هرگز مبدا نیست، چون Enter در فهرست‌های کشویی
///   رفتار بومی خودش را دارد (تایید گزینه) و گرفتن آن باعث انتخاب اشتباه صندوق/حساب می‌شود؛
///   ولی مقصد Enter هست، پس جابه‌جایی از فیلد قبلی روی آن می‌نشیند.
/// - `textarea` (یادداشت چندخطی)، دکمه‌ها و چک‌باکس‌ها رد می‌شوند.
/// - عنصری که `data-enter-nav-ignore` دارد یا داخل `[data-enter-nav="off"]` است نادیده گرفته
///   می‌شود؛ برای کادر جست‌وجو یا هر جایی که Enter معنای دیگری دارد.
/// - اگر فیلد `aria-expanded="true"` داشته باشد (لیست پیشنهاد باز)، Enter دست‌نخورده می‌ماند تا
///   انتخاب پیشنهاد با Enter کار کند.
/// - در آخرین فیلد فرم، Enter رفتار پیش‌فرض مرورگر را دارد (ثبت خودکار انجام نمی‌شود).
/// `Shift+Enter` به فیلد قبلی برمی‌گردد.

const NON_TEXT_INPUT_TYPES = new Set([
  "checkbox",
  "radio",
  "file",
  "range",
  "color",
  "hidden",
  "submit",
  "button",
  "reset",
  "image",
]);

function isNavigableField(el: Element): el is HTMLElement {
  if (!(el instanceof HTMLElement)) return false;
  if (el.hasAttribute("data-enter-nav-ignore")) return false;
  if (el.tagName === "SELECT") return !(el as HTMLSelectElement).disabled;
  if (el.tagName !== "INPUT") return false;
  const input = el as HTMLInputElement;
  if (NON_TEXT_INPUT_TYPES.has(input.type)) return false;
  return !input.disabled && !input.readOnly;
}

/** فیلدهای قابل جابه‌جایی داخل یک ظرف، به ترتیب طبیعی DOM (همان ترتیبی که کاربر می‌بیند). */
export function enterNavFields(container: HTMLElement): HTMLElement[] {
  return Array.from(container.querySelectorAll<HTMLElement>("input, select")).filter(
    (el) => isNavigableField(el) && el.getClientRects().length > 0,
  );
}

function focusField(el: HTMLElement, { preventScroll = false }: { preventScroll?: boolean } = {}) {
  el.focus({ preventScroll });
  // مبلغ و عدد: انتخاب کامل تا رقم تازه جای مقدار قبلی را بگیرد (نه اینکه به آن چسبیده شود).
  if (el instanceof HTMLInputElement && (el.inputMode === "numeric" || el.type === "number" || el.type === "tel")) {
    try {
      el.select();
    } catch {
      // بعضی تایپ‌ها در بعضی مرورگرها select را نمی‌پذیرند؛ فوکوس به‌تنهایی هم کافی است.
    }
  }
}

/** فوکوس روی اولین فیلد یک ظرف (برای باز شدن پنل/دیالوگ). اگر فیلدی نبود false برمی‌گرداند. */
export function focusFirstField(container: HTMLElement | null | undefined): boolean {
  if (!container) return false;
  const [first] = enterNavFields(container);
  if (!first) return false;
  // پنل نباید هنگام باز شدن به وسط اسکرول بپرد؛ فوکوس بدون اسکرول انجام می‌شود.
  focusField(first, { preventScroll: true });
  return true;
}

/** روی ظرف فرم بگذارید: `<div onKeyDown={useEnterNavigation()}>`. */
export function useEnterNavigation() {
  return useCallback((event: React.KeyboardEvent<HTMLElement>) => {
    if (event.key !== "Enter") return;
    // Ctrl/Cmd+Enter و Alt+Enter معنای دیگری دارند (ثبت سریع / میان‌بر) و دست‌نخورده می‌مانند.
    if (event.ctrlKey || event.metaKey || event.altKey) return;

    const origin = event.target;
    if (!(origin instanceof HTMLInputElement)) return;
    if (!isNavigableField(origin)) return;
    if (origin.closest('[data-enter-nav="off"]')) return;
    if (origin.getAttribute("aria-expanded") === "true") return;

    const fields = enterNavFields(event.currentTarget);
    const index = fields.indexOf(origin);
    if (index === -1) return;

    const next = fields[index + (event.shiftKey ? -1 : 1)];
    if (!next) return;

    event.preventDefault();
    focusField(next);
  }, []);
}
