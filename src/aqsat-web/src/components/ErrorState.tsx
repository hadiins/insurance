import { WarningOctagonIcon } from "@phosphor-icons/react";

/** The inline leg of the same triad: a compact, one-line failure notice for a form, a toolbar or a
 * drawer footer, where a full ErrorState block would swamp the content it sits in. Same mark, same
 * tone and same Persian wording rule as ErrorState — the only thing that changes is the weight.
 *
 * Layout classes (margins, font-size) are passed through `className` so each call site keeps the
 * spacing it had before this component existed; colour/border/icon never vary. */
export function ErrorBanner({
  message,
  className = "mb-4",
  onRetry,
}: {
  /** `null` renders nothing, so call sites can pass an optional error state straight through. */
  message: string | null | undefined;
  className?: string;
  onRetry?: () => void;
}) {
  if (!message) return null;

  return (
    <div
      role="alert"
      className={`flex items-start gap-2 rounded-(--r) border border-(--ember)/30 bg-(--ember)/10 px-3 py-2 text-(--ember) ${className}`}
    >
      <WarningOctagonIcon size={15} weight="fill" className="mt-0.5 shrink-0" />
      <span className="min-w-0 flex-1">{message}</span>
      {onRetry && (
        <button
          type="button"
          onClick={onRetry}
          className="shrink-0 rounded-(--r) border border-(--ember)/45 px-2 py-0.5 font-semibold transition-colors hover:bg-(--ember)/15"
        >
          تلاش دوباره
        </button>
      )}
    </div>
  );
}

/** The error leg of the loading/empty/error triad (CLAUDE.md rule 16). A failure must never
 * look like "no data", so this states what failed, in Persian, and offers the retry — the
 * technical detail stays in the log.
 *
 * The mark is deliberately louder than EmptyState's: a filled octagon in the danger tone,
 * so a failure never reads as an ordinary empty list at a glance. */
export function ErrorState({
  title = "بارگذاری اطلاعات ناموفق بود",
  description,
  onRetry,
}: {
  title?: string;
  description?: string | null;
  onRetry?: () => void;
}) {
  return (
    <div className="rounded-(--r-lg) border border-(--ember)/30 bg-(--ember)/6 px-4 py-10 text-center">
      <WarningOctagonIcon size={30} weight="fill" className="mx-auto mb-3 text-(--ember)" />
      <div className="mb-1.5 text-[13.5px] font-semibold text-(--ember)">{title}</div>
      {description && (
        <div className="mx-auto mb-5 max-w-md text-[12.5px] leading-relaxed text-(--ice-3)">{description}</div>
      )}
      {onRetry && (
        <button
          type="button"
          onClick={onRetry}
          className="rounded-(--r) border border-(--ember)/45 px-3.5 py-1.5 text-[12.5px] font-semibold text-(--ember) transition-colors hover:bg-(--ember)/15"
        >
          تلاش دوباره
        </button>
      )}
    </div>
  );
}
