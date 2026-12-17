import { useMemo, useState } from "react";
import { BookOpenIcon } from "@phosphor-icons/react";
import { SlideOver } from "../../components/SlideOver";
import type { PageKind } from "../../app/types";
import { GENERIC_HELP, HELP_NAV, HELP_PAGES, helpFor, type HelpEntry, type HelpLink } from "./pageHelp";

/// دکمهٔ راهنما → this panel. It reads the active tab's PageKind, not the URL, and falls back to
/// GENERIC_HELP so the button always produces something useful. Content is plain Persian for a
/// first-time user; the search box at the bottom exists because someone who does not know the app
/// also does not know which page holds the answer.
/// Mounted only while open (Stage unmounts it on close), so the search box starts empty every time
/// and a page switch cannot show the previous page's query.
export function HelpPanel({
  onClose,
  page,
  pageTitle,
  onOpenPage,
}: {
  onClose: () => void;
  page: PageKind | null;
  pageTitle: string;
  onOpenPage: (link: HelpLink) => void;
}) {
  const [query, setQuery] = useState("");
  const entry: HelpEntry = helpFor(page) ?? GENERIC_HELP;
  const documented = helpFor(page) !== null;

  const q = query.trim();
  const results = useMemo(() => {
    const pages = HELP_PAGES.filter(({ navigable }) => navigable);
    if (q.length === 0) return pages;
    return pages.filter(({ entry: item }) => {
      const haystack = [
        item.title,
        item.summary,
        ...(item.keywords ?? []),
        ...(item.shortcuts ?? []),
        ...item.sections.map((s) => `${s.heading} ${s.body ?? ""} ${(s.steps ?? []).join(" ")}`),
      ]
        .join(" ")
        .toLowerCase();
      return haystack.includes(q.toLowerCase());
    });
  }, [q]);

  return (
    <SlideOver
      open
      onOpenChange={(open) => {
        if (!open) onClose();
      }}
      title={
        <span className="inline-flex items-center gap-1.5">
          <BookOpenIcon size={16} />
          راهنما
        </span>
      }
      subtitle={pageTitle ? `صفحهٔ «${pageTitle}»` : undefined}
    >
      <div className="border-b border-(--edge) pb-3">
        <h3 className="text-[13.5px] font-bold text-(--ice)">{entry.title}</h3>
        <p className="mt-1 text-[12.5px] leading-relaxed text-(--ice-2)">{entry.summary}</p>
        {!documented && (
          <p className="mt-2 rounded-(--r) border border-(--edge-2) bg-(--pane) px-2.5 py-1.5 text-[11.5px] text-(--ice-3)">
            هنوز راهنمای اختصاصی برای این صفحه نوشته نشده است؛ اگر بخشی از کار را پیدا نکردید، از کادر پایین همین پنجره کمک بگیرید.
          </p>
        )}
      </div>

      <div className="mt-3 space-y-4">
        {entry.sections.map((section) => (
          <section key={section.heading}>
            <h4 className="mb-1 text-[12.5px] font-bold text-(--ice)">{section.heading}</h4>
            {section.body && (
              <p className="text-[12.5px] leading-relaxed text-(--ice-2)">{section.body}</p>
            )}
            {section.steps && section.steps.length > 0 && (
              <ol className="mt-1.5 space-y-1.5">
                {section.steps.map((step, index) => (
                  <li key={step} className="flex items-start gap-2 text-[12.5px] leading-relaxed text-(--ice-2)">
                    <span className="mt-px grid h-5 w-5 shrink-0 place-items-center rounded-full border border-(--edge-2) bg-(--pane) text-[11px] font-bold tabular-nums text-(--ice-3)">
                      {index + 1}
                    </span>
                    <span>{step}</span>
                  </li>
                ))}
              </ol>
            )}
          </section>
        ))}

        {entry.shortcuts && entry.shortcuts.length > 0 && (
          <section>
            <h4 className="mb-1.5 text-[12.5px] font-bold text-(--ice)">میان‌برهای صفحه‌کلید</h4>
            <ul className="flex flex-wrap gap-1.5">
              {entry.shortcuts.map((shortcut) => {
                const separator = shortcut.indexOf("=");
                return (
                  <li
                    key={shortcut}
                    className="rounded-(--r) border border-(--edge-2) bg-(--pane) px-2 py-1 text-[11.5px] text-(--ice-2)"
                  >
                    {separator === -1 ? (
                      shortcut
                    ) : (
                      <>
                        <kbd className="font-mono text-[11px] text-(--ice)">{shortcut.slice(0, separator).trim()}</kbd>{" "}
                        {shortcut.slice(separator + 1).trim()}
                      </>
                    )}
                  </li>
                );
              })}
            </ul>
          </section>
        )}

        {entry.tips && entry.tips.length > 0 && (
          <section className="rounded-(--r) border border-(--mint)/25 bg-(--mint)/6 px-3 py-2.5">
            <h4 className="mb-1.5 text-[12.5px] font-bold text-(--ice)">نکته‌های مهم</h4>
            <ul className="space-y-1.5">
              {entry.tips.map((tip) => (
                <li key={tip} className="flex items-start gap-2 text-[12.5px] leading-relaxed text-(--ice-2)">
                  <span className="mt-1.5 h-1.5 w-1.5 shrink-0 rounded-full bg-(--mint)" />
                  <span>{tip}</span>
                </li>
              ))}
            </ul>
          </section>
        )}

        {entry.related && entry.related.length > 0 && (
          <section>
            <h4 className="mb-1.5 text-[12.5px] font-bold text-(--ice)">صفحه‌های مرتبط</h4>
            <div className="flex flex-wrap gap-2">
              {entry.related.map((link) => (
                <button
                  key={link.navType}
                  type="button"
                  onClick={() => onOpenPage(link)}
                  className="rounded-(--r) border border-(--edge-2) bg-(--pane) px-2.5 py-1.5 text-[11.5px] font-semibold text-(--ice-2) transition-colors hover:bg-(--hov) hover:text-(--ice)"
                >
                  {link.title}
                </button>
              ))}
            </div>
          </section>
        )}
      </div>

      <div className="mt-5 border-t border-(--edge) pt-3.5">
        <h4 className="mb-1.5 text-[12.5px] font-bold text-(--ice)">راهنمای صفحه‌های دیگر</h4>
        <input
          value={query}
          onChange={(e) => setQuery(e.target.value)}
          placeholder="بنویسید دنبال چه کاری هستید؛ مثلاً «ثبت پرداخت»…"
          className="w-full rounded-(--r) border border-(--edge-2) bg-(--fld) px-3 py-2 text-[12.5px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
        />

        {results.length === 0 ? (
          <p className="mt-2.5 text-[12px] text-(--ice-3)">
            راهنمایی با این عبارت پیدا نشد. عبارت کوتاه‌تری بنویسید؛ مثلاً «قسط»، «مشتری» یا «بیمه‌نامه».
          </p>
        ) : (
          <div className="mt-2.5 space-y-1.5">
            {results.map(({ page: resultPage, entry: item }) => {
              const nav = HELP_NAV[resultPage];
              if (!nav) return null;
              return (
              <button
                key={resultPage}
                type="button"
                onClick={() =>
                  onOpenPage({ page: resultPage, navType: nav.navType, title: item.title, kind: nav.kind })
                }
                className="block w-full rounded-(--r) border border-(--edge) bg-(--pane) px-3 py-2 text-start transition-colors hover:bg-(--hov)"
              >
                <span className="block text-[12.5px] font-semibold text-(--ice)">{item.title}</span>
                <span className="mt-0.5 block text-[11.5px] leading-relaxed text-(--ice-3)">
                  {item.summary}
                </span>
              </button>
              );
            })}
          </div>
        )}
      </div>

      <p className="mt-4 text-[11px] text-(--ice-3)">
        این پنجره با کلید Esc یا ضربدر بالای آن بسته می‌شود.
      </p>
    </SlideOver>
  );
}
