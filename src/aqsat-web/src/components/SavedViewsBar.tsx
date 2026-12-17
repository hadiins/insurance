import { useState } from "react";
import { FloppyDiskIcon, PlusIcon, XIcon } from "@phosphor-icons/react";
import type { SavedView } from "../lib/savedViews";

/** Chips above a list's filters. Clicking a chip applies that preset; the small × removes it.
 * Naming is inline (no modal) so saving a view does not interrupt the operator's flow. */
export function SavedViewsBar<T>({
  views,
  onApply,
  onSave,
  onRemove,
}: {
  views: SavedView<T>[];
  onApply: (values: T) => void;
  onSave: (name: string) => void;
  onRemove: (id: string) => void;
}) {
  const [naming, setNaming] = useState(false);
  const [name, setName] = useState("");

  function submit() {
    onSave(name);
    setName("");
    setNaming(false);
  }

  return (
    <div className="mb-3 flex flex-wrap items-center gap-1.5">
      <span className="text-[11px] text-(--ice-3)">نماهای ذخیره‌شده:</span>
      {views.length === 0 && !naming && <span className="text-[11px] text-(--ice-3)">هنوز نمایی ذخیره نشده</span>}

      {views.map((view) => (
        <span
          key={view.id}
          className="inline-flex items-center overflow-hidden rounded-full border border-(--edge-2) bg-(--btn-bg)"
        >
          <button
            type="button"
            onClick={() => onApply(view.values)}
            title={`اعمال «${view.name}»`}
            className="px-2.5 py-1 text-[11.5px] text-(--ice-2) transition-colors hover:bg-(--btn-hov) hover:text-(--ice)"
          >
            {view.name}
          </button>
          <button
            type="button"
            onClick={() => onRemove(view.id)}
            aria-label={`حذف نمای ${view.name}`}
            className="border-s border-(--edge-2) px-1.5 py-1 text-(--ice-3) transition-colors hover:bg-(--btn-hov) hover:text-(--ember)"
          >
            <XIcon size={10} />
          </button>
        </span>
      ))}

      {naming ? (
        <span className="inline-flex items-center gap-1 rounded-full border border-(--mint) bg-(--fld) pe-1">
          <input
            autoFocus
            value={name}
            onChange={(e) => setName(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === "Enter") {
                e.preventDefault();
                submit();
              } else if (e.key === "Escape") {
                setName("");
                setNaming(false);
              }
            }}
            placeholder="نام نما…"
            className="w-32 bg-transparent px-2 py-1 text-[11.5px] text-(--ice) outline-none focus-visible:ring-1 focus-visible:ring-(--mint)"
          />
          <button
            type="button"
            onClick={submit}
            disabled={!name.trim()}
            aria-label="ذخیره نما"
            className="rounded-full p-1 text-(--mint) transition-colors hover:bg-(--hov) disabled:opacity-40"
          >
            <FloppyDiskIcon size={13} />
          </button>
        </span>
      ) : (
        <button
          type="button"
          onClick={() => setNaming(true)}
          className="inline-flex items-center gap-1 rounded-full border border-dashed border-(--edge-2) px-2 py-1 text-[11px] text-(--ice-3) transition-colors hover:border-(--mint) hover:text-(--mint)"
        >
          <PlusIcon size={10} />
          ذخیرهٔ نمای فعلی
        </button>
      )}
    </div>
  );
}
