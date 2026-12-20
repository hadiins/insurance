import type { ReactNode } from "react";

/** The one page heading: title, optional accent word, description and an actions slot.
 * Before this each page hand-wrote its own <h2> in one of four font sizes. */
export function PageHeader({
  title,
  accent,
  description,
  actions,
  breadcrumb,
}: {
  title: ReactNode;
  /** The lighter second half of the title («فهرست» + «مشتریان»). */
  accent?: ReactNode;
  description?: ReactNode;
  actions?: ReactNode;
  /** A <Breadcrumb /> rendered above the title. */
  breadcrumb?: ReactNode;
}) {
  return (
    <div className="mb-4.5">
      {breadcrumb}
      <div className="flex flex-wrap items-start justify-between gap-2">
        <div className="min-w-0">
          <h2 className="mb-1 text-xl font-extrabold tracking-tight text-(--ice)">
            {title}
            {accent && <em className="font-extralight not-italic text-(--ice-2)"> {accent}</em>}
          </h2>
          {description && <div className="text-[12.5px] text-(--ice-3)">{description}</div>}
        </div>
        {actions && <div className="flex flex-wrap items-center gap-2">{actions}</div>}
      </div>
    </div>
  );
}
