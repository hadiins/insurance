import { useCallback, useState } from "react";
import { getActiveOrgId } from "./api";

export interface SavedView<T> {
  id: string;
  name: string;
  values: T;
}

const LIMIT = 20;

/** Saved filter views are per browser, per agency, per page. The agency id is part of the key so a
 * user who switches organizations never applies one agency's view to another's data. */
function storageKey(page: string): string {
  return `aqsat_views:${getActiveOrgId() ?? "none"}:${page}`;
}

function load<T>(page: string): SavedView<T>[] {
  try {
    const raw = localStorage.getItem(storageKey(page));
    if (raw === null) return [];
    const parsed: unknown = JSON.parse(raw);
    if (!Array.isArray(parsed)) return [];
    return parsed.filter(
      (v): v is SavedView<T> =>
        typeof v === "object" && v !== null && typeof (v as SavedView<T>).id === "string" &&
        typeof (v as SavedView<T>).name === "string",
    );
  } catch {
    return [];
  }
}

/** Named filter presets for a list page. Only filter fields should be stored — never free-text
 * search, which can contain a national id or mobile number the user did not mean to persist. */
export function useSavedViews<T>(page: string) {
  const [views, setViews] = useState<SavedView<T>[]>(() => load<T>(page));

  const persist = useCallback(
    (next: SavedView<T>[]) => {
      setViews(next);
      try {
        localStorage.setItem(storageKey(page), JSON.stringify(next));
      } catch {
        // Storage disabled/full — the views just will not survive a refresh.
      }
    },
    [page],
  );

  const save = useCallback(
    (name: string, values: T) => {
      const trimmed = name.trim();
      if (!trimmed) return;
      const view: SavedView<T> = { id: `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 8)}`, name: trimmed, values };
      // Same name overwrites: the operator re-saved the view they were looking at.
      const withoutSameName = views.filter((v) => v.name !== trimmed);
      persist([view, ...withoutSameName].slice(0, LIMIT));
    },
    [persist, views],
  );

  const remove = useCallback(
    (id: string) => persist(views.filter((v) => v.id !== id)),
    [persist, views],
  );

  return { views, save, remove };
}
