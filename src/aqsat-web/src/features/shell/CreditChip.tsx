import { useCallback, useEffect, useState } from "react";
import { api } from "../../lib/api";
import { fa } from "../../lib/persian";
import { BatteryWarningIcon, CoinsIcon } from "@phosphor-icons/react";
import { subscribeToDataChanges } from "../../lib/dataEvents";

interface AgencyCreditBalanceDto {
  balance: number;
  lastGrantQuantity: number;
  everGranted: boolean;
}

const POLL_INTERVAL_MS = 60_000;

/// Owner-set low-balance thresholds (owner decision 2026-10-13, change 1): below 20% of the most
/// recent grant the chip turns amber (a warning to restock soon), below 5% it turns red (a hard
/// "buy now or the next verification blocks"). Percentages are of lastGrantQuantity, not of some
/// absolute number, so a 100-credit agency and a 1000-credit agency get the same relative warning.
const WARN_RATIO = 0.20;
const CRITICAL_RATIO = 0.05;

type CreditLevel = "empty" | "critical" | "warn" | "ok" | "locked";

function levelOf(balance: AgencyCreditBalanceDto): CreditLevel {
  // A brand-new agency that has never been granted any credits is «locked», not «empty» — showing
  // a red zero would misread as "you ran out" when the truth is "none has been sold yet".
  if (!balance.everGranted) return "locked";
  if (balance.balance <= 0) return "empty";
  if (balance.lastGrantQuantity <= 0) return "ok"; // granted but size unknown — can't compute a ratio
  const ratio = balance.balance / balance.lastGrantQuantity;
  if (ratio < CRITICAL_RATIO) return "critical";
  if (ratio < WARN_RATIO) return "warn";
  return "ok";
}

const LEVEL_TITLE: Record<CreditLevel, string> = {
  locked: "اعتبار اعتبارسنجی — هنوز اعتباری برای این نمایندگی ثبت نشده است",
  empty: "اعتبار اعتبارسنجی تمام شد — برای ادامهٔ اعتبارسنجی از مالک پلتفرم اعتبار تهیه کنید",
  critical: "اعتبار اعتبارسنجی در حال پایان است — به‌زودی از مالک پلتفرم اعتبار تهیه کنید",
  warn: "اعتبار اعتبارسنجی — رو به کاهش است؛ در فرصت مناسب اعتبار تهیه کنید",
  ok: "اعتبار اعتبارسنجی نمایندگی",
};

/// The always-visible verification-credit counter in the header, right beside the notification
/// bell (owner decision 2026-10-13, change 1). Deliberately shows ONLY the count and a single
/// colored icon — a number, colored so the agency reads its credit health at a glance, without a
/// chart or a click-through that would pull them off the page. Red is the standing alert color so
/// the agency keeps one eye on it; amber warns before red; a healthy or never-granted agency reads
/// muted so the chip recedes until it matters.
export function CreditChip() {
  const [balance, setBalance] = useState<AgencyCreditBalanceDto | null>(null);

  const reload = useCallback(() => {
    api
      .get<AgencyCreditBalanceDto>("/agency/credits/balance")
      .then(setBalance)
      .catch(() => setBalance(null));
  }, []);

  useEffect(() => {
    reload();
    const poll = setInterval(reload, POLL_INTERVAL_MS);
    // A grant (owner) or a consumed inquiry both move the balance — the same data-change signal
    // the pages use keeps the chip honest without waiting for the next poll.
    const unsubscribe = subscribeToDataChanges(reload);
    return () => {
      clearInterval(poll);
      unsubscribe();
    };
  }, [reload]);

  // A failed balance read renders nothing rather than a fabricated «۰» — same rule as the nav
  // badges: a silent zero here would read as "you have no credits" when it may just be a blip.
  if (balance === null) return null;

  const level = levelOf(balance);
  const count = balance.balance;
  const critical = level === "critical" || level === "empty";

  const countClass =
    level === "critical" || level === "empty"
      ? "text-(--ember)"
      : level === "warn"
        ? "text-(--amber)"
        : level === "ok"
          ? "text-(--moss)"
          : "text-(--ice-3)";

  return (
    <span
      title={LEVEL_TITLE[level]}
      className="flex flex-none items-center gap-1 rounded-(--r) border border-(--edge) px-1.5 py-1 text-[10.5px] font-semibold sm:px-2 sm:text-[11.5px]"
    >
      {critical ? (
        <BatteryWarningIcon size={15} weight="bold" className={countClass} />
      ) : (
        <CoinsIcon size={15} weight="bold" className={countClass} />
      )}
      <span className={countClass}>اعتبار {fa(count)}</span>
    </span>
  );
}
