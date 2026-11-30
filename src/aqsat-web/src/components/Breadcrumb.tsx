import { CaretLeftIcon } from "@phosphor-icons/react";

export interface Crumb {
  label: string;
  /** Omit on the current (last) crumb — it is the page you are already on. */
  onClick?: () => void;
}

/** Report drill-down path. The separator points left because the list reads right-to-left, so the
 * caret shows which way the hierarchy descends. */
export function Breadcrumb({ items }: { items: Crumb[] }) {
  return (
    <nav aria-label="مسیر" className="mb-3 flex flex-wrap items-center gap-1 text-[11.5px] text-(--ice-3)">
      {items.map((crumb, index) => {
        const isLast = index === items.length - 1;
        return (
          <span key={`${crumb.label}-${index}`} className="flex items-center gap-1">
            {index > 0 && <CaretLeftIcon size={10} className="shrink-0 text-(--ice-3)" aria-hidden />}
            {crumb.onClick ? (
              <button
                type="button"
                onClick={crumb.onClick}
                className="rounded-(--r-sharp) px-0.5 transition-colors hover:text-(--ice)"
              >
                {crumb.label}
              </button>
            ) : (
              <span
                aria-current={isLast ? "page" : undefined}
                className={isLast ? "font-semibold text-(--ice-2)" : undefined}
              >
                {crumb.label}
              </span>
            )}
          </span>
        );
      })}
    </nav>
  );
}
