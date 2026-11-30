import { useEffect, useState } from "react";

function readParam(name: string): string | null {
  try {
    return new URLSearchParams(window.location.search).get(name);
  } catch {
    return null;
  }
}

/** Keeps one report filter in the URL (AGENTS.md §1.4 — drill-down keeps its parameters in the
 * URL so a link can be shared or refreshed). The URL is written with replaceState, so it never
 * adds a history entry or reloads the workspace. Names are namespaced per report (`aging.bucket`,
 * `pnl.from`) because every tab shares one address bar. */
export function useUrlParam<T extends string>(name: string, initial: T): [T, (value: T) => void] {
  const [value, setValue] = useState<T>(() => (readParam(name) as T | null) ?? initial);

  useEffect(() => {
    try {
      const url = new URL(window.location.href);
      if (value) url.searchParams.set(name, value);
      else url.searchParams.delete(name);
      window.history.replaceState(null, "", url.toString());
    } catch {
      // URL sync is a convenience; a failure here must never break the report.
    }
  }, [name, value]);

  return [value, setValue];
}
