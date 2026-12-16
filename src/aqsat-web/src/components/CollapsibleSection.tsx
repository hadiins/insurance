import { useState, type ReactNode } from "react";
import { CaretDownIcon } from "@phosphor-icons/react";

/** AGENTS.md §1.2 — optional/advanced fields stay out of the way until they are needed. A native
 * `<details>` carries the open/close and keyboard behaviour itself, so the disclosure works with
 * Enter/Space and without any ARIA of our own; only the marker and the caret are styled.
 *
 * `defaultOpen` is what the *first* render shows — it is not a controlled prop, so the agent can
 * still close a section the page decided to open (a contract text that already has a custom value,
 * for instance). */
export function CollapsibleSection({
  title,
  description,
  defaultOpen = false,
  className = "",
  children,
}: {
  title: string;
  description?: string;
  defaultOpen?: boolean;
  className?: string;
  children: ReactNode;
}) {
  const [open, setOpen] = useState(defaultOpen);

  return (
    <details
      open={open}
      onToggle={(event) => setOpen(event.currentTarget.open)}
      className={`group rounded-(--r-lg) border border-(--edge) bg-(--pane) ${className}`}
    >
      <summary className="flex cursor-pointer list-none items-center justify-between gap-2 px-4 py-2.5 text-[12.5px] font-semibold text-(--ice-2) [&::-webkit-details-marker]:hidden">
        <span className="min-w-0">
          <span className="block">{title}</span>
          {description && (
            <span className="mt-0.5 block text-[11px] font-normal leading-relaxed text-(--ice-3)">
              {description}
            </span>
          )}
        </span>
        <CaretDownIcon
          size={14}
          className="shrink-0 text-(--ice-3) transition-transform group-open:rotate-180"
        />
      </summary>
      <div className="border-t border-(--edge) px-4 py-3">{children}</div>
    </details>
  );
}