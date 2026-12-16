/// یک خط یادآوری زیر فرم‌های پرورودی: کاربر تازه‌کار نمی‌داند Enter هم فیلد را عوض می‌کند،
/// و کاربر حرفه‌ای هم باید مطمئن شود Shift+Enter و Esc چه کاری می‌کنند. متن‌ها کوتاه و فارسی‌اند
/// و کلیدها با ظاهر کیبورد (kbd) نمایش داده می‌شوند تا با متن توضیح اشتباه نشوند.
export function KeyboardHint({ items }: { items: string[] }) {
  return (
    <div className="mt-2 flex flex-wrap items-center gap-x-3 gap-y-1.5 text-[11px] text-(--ice-3)">
      {items.map((item) => {
        const separator = item.indexOf("=");
        // «Enter = فیلد بعدی» یک میان‌بر است؛ جملهٔ بدون «=» توضیح ساده است و کیبورد نمی‌گیرد.
        if (separator === -1) {
          return (
            <span key={item} className="inline-flex items-center gap-1">
              {item}
            </span>
          );
        }
        return (
          <span key={item} className="inline-flex items-center gap-1">
            <kbd className="rounded border border-(--edge-2) bg-(--pane) px-1.5 py-0.5 font-mono text-[10.5px] text-(--ice-2)">
              {item.slice(0, separator).trim()}
            </kbd>
            <span>{item.slice(separator + 1).trim()}</span>
          </span>
        );
      })}
    </div>
  );
}
