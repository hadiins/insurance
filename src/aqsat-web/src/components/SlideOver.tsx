import * as Dialog from "@radix-ui/react-dialog";
import { XIcon } from "@phosphor-icons/react";
import type { ReactNode } from "react";
import { focusFirstField } from "../lib/enterNavigation";

/** Reusable slide-over panel (AGENTS.md §1.4): a record's detail opens beside the list instead of
 * navigating away. Built on Radix Dialog, already a dependency, so focus trap, ESC and scroll lock
 * come for free. In RTL it slides in from the physical left, away from the right-hand sidebar. */
export function SlideOver({
  open,
  onOpenChange,
  title,
  subtitle,
  actions,
  children,
  footer,
}: {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  title: ReactNode;
  subtitle?: ReactNode;
  actions?: ReactNode;
  children: ReactNode;
  footer?: ReactNode;
}) {
  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Portal>
        <Dialog.Overlay className="aqsat-fade fixed inset-0 z-[70] bg-black/45" />
        <Dialog.Content
          aria-describedby={undefined}
          // Radix normally focuses the first tabbable element, which here is the «بستن» button in
          // the header — so the very first Enter would close the panel the user just opened.
          // Focusing the first form field instead keeps Enter meaning "next field". Read-only
          // panels have no field, and then the default (close button) is the honest behaviour.
          onOpenAutoFocus={(event) => {
            if (focusFirstField(event.currentTarget as HTMLElement)) event.preventDefault();
          }}
          className="aqsat-slide-in fixed inset-y-0 left-0 z-[70] flex w-[min(440px,100vw)] flex-col border-r border-(--edge-2) bg-(--pane) shadow-[var(--sh)] outline-none"
        >
          <div className="flex items-start gap-2 border-b border-(--edge) px-4 py-3.5">
            <div className="min-w-0 flex-1">
              <Dialog.Title className="truncate text-[14.5px] font-bold text-(--ice)">{title}</Dialog.Title>
              {subtitle && <div className="mt-0.5 truncate text-[12px] text-(--ice-3)">{subtitle}</div>}
            </div>
            {actions}
            <Dialog.Close asChild>
              <button
                type="button"
                aria-label="بستن"
                title="بستن (Esc)"
                className="shrink-0 rounded-(--r) border border-(--edge-2) bg-(--btn-bg) p-1.5 text-(--ice-3) transition-colors hover:bg-(--btn-hov) hover:text-(--ice)"
              >
                <XIcon size={15} />
              </button>
            </Dialog.Close>
          </div>
          <div className="min-h-0 flex-1 overflow-y-auto px-4 py-3.5">{children}</div>
          {footer && <div className="border-t border-(--edge) px-4 py-3">{footer}</div>}
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}
