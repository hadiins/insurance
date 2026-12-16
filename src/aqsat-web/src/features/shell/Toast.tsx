import { useEffect } from "react";
import { useTabsStore } from "../../app/store/tabsStore";

export function Toast() {
  const message = useTabsStore((s) => s.toastMessage);
  const dismissToast = useTabsStore((s) => s.dismissToast);

  useEffect(() => {
    if (!message) return;
    const t = setTimeout(dismissToast, 2200);
    return () => clearTimeout(t);
  }, [message, dismissToast]);

  return (
    <div
      className={`fixed bottom-3 start-3 z-[70] flex max-w-[calc(100vw-1.5rem)] items-center gap-2.5 rounded-(--r-lg) border border-(--edge-2) bg-(--slate-2) px-3 py-2.5 text-[12px] text-(--ice) shadow-[var(--sh)] transition-transform duration-300 sm:bottom-5.5 sm:start-5.5 sm:px-4.5 sm:text-[12.5px] ${
        message ? "translate-y-0" : "translate-y-[160%]"
      }`}
    >
      <span className="h-1.5 w-1.5 flex-none rounded-full bg-(--mint) shadow-[var(--gl-mint)]" />
      <span>{message}</span>
    </div>
  );
}
