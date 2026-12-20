import * as Dialog from "@radix-ui/react-dialog";
import type { ReactNode } from "react";
import { DIALOG_WIDTH, type DialogSize } from "./layoutTokens";

/** The one dialog shell: centered, scrollable when taller than the screen, with a title,
 * optional description and a footer row. Replaces the per-dialog copy of the same
 * fixed / min-h-full / place-items-center / p-5 wrapper (and the drifting z-index).
 *
 * Passing `onSubmit` renders a real <form>, so Enter in a field submits instead of doing nothing. */
export function FormDialog({
  open = true,
  onOpenChange,
  title,
  description,
  size = "md",
  footer,
  onSubmit,
  busy = false,
  stacked = false,
  onOpenAutoFocus,
  children,
}: {
  open?: boolean;
  onOpenChange?: (open: boolean) => void;
  title: ReactNode;
  description?: ReactNode;
  size?: DialogSize;
  footer?: ReactNode;
  onSubmit?: () => void;
  /** While true the dialog ignores close requests (ESC, overlay click). */
  busy?: boolean;
  /** True when this dialog can open on top of a SlideOver (z-[70]): renders at z-[80]
   * instead of the default z-[60]. */
  stacked?: boolean;
  /** Passed through to Radix's Dialog.Content, e.g. to focus a specific field instead of the
   * first focusable element. */
  onOpenAutoFocus?: (event: Event) => void;
  children: ReactNode;
}) {
  const body = (
    <>
      <Dialog.Title className="mb-1.5 text-[15px] font-bold text-(--ice)">{title}</Dialog.Title>
      {description && (
        <Dialog.Description className="mb-4.5 text-[13px] leading-relaxed text-(--ice-2)">
          {description}
        </Dialog.Description>
      )}
      {children}
      {footer && <div className="mt-5 flex justify-end gap-2">{footer}</div>}
    </>
  );

  const panel = `w-full ${DIALOG_WIDTH[size]} rounded-(--r-lg) border border-(--edge-2) bg-(--slate) p-5.5 shadow-[var(--sh)]`;
  const z = stacked ? "z-[80]" : "z-[60]";

  return (
    <Dialog.Root open={open} onOpenChange={(next) => !busy && onOpenChange?.(next)}>
      <Dialog.Portal>
        <Dialog.Overlay className={`aqsat-fade fixed inset-0 ${z} bg-black/55`} />
        {/* Without a description Radix warns in dev; an explicit undefined suppresses it. */}
        <Dialog.Content
          {...(description ? {} : { "aria-describedby": undefined })}
          onOpenAutoFocus={onOpenAutoFocus}
          className={`fixed inset-0 ${z} overflow-y-auto`}
        >
          <div className="grid min-h-full place-items-center p-5">
            {onSubmit ? (
              <form
                onSubmit={(event) => {
                  event.preventDefault();
                  onSubmit();
                }}
                className={panel}
              >
                {body}
              </form>
            ) : (
              <div className={panel}>{body}</div>
            )}
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}
