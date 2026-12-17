import { useEffect, useMemo, useState } from "react";
import { NAV } from "../../app/navConfig";
import { versionLabel } from "../../app/version";
import { useTabsStore } from "../../app/store/tabsStore";
import { useAuthStore } from "../../app/store/authStore";
import type { NavItem } from "../../app/types";
import { SidebarGroup } from "./SidebarGroup";
import { useNavBadges } from "./useNavBadges";

const DEFAULT_OPEN = new Set(NAV.filter((g) => g.defaultOpen).map((g) => g.id));
const EMPTY_PERMISSIONS: string[] = [];
/** Tailwind's `lg` breakpoint. Below it the 250px panel leaves a 390px phone only 140px for the
 * content and pushes the header actions off-screen, so the rail is the default there. */
const PANEL_MEDIA = "(max-width: 1023px)";

export function Sidebar() {
  const [query, setQuery] = useState("");
  const [openGroups, setOpenGroups] = useState<Set<string>>(DEFAULT_OPEN);
  // A phone or a narrow window opens on the 56px rail; the toggle below still lets a user open
  // the full panel on purpose (and the search field it carries).
  const [collapsed, setCollapsed] = useState(
    () => typeof window !== "undefined" && window.matchMedia(PANEL_MEDIA).matches,
  );
  
  const tabs = useTabsStore((s) => s.tabs);
  const activeKey = useTabsStore((s) => s.activeKey);
  const openTab = useTabsStore((s) => s.openTab);
  const activeNavType = tabs.find((t) => t.key === activeKey)?.navType ?? null;
  const permissions = useAuthStore((s) => s.user?.permissions) ?? EMPTY_PERMISSIONS;
  const badges = useNavBadges();

  // Follow window resizes instead of remembering the last viewport's choice: a panel left open
  // after the window narrows would bring back the 140px sliver this exists to avoid.
  useEffect(() => {
    const panelMedia = window.matchMedia(PANEL_MEDIA);
    const onPanelChange = (event: MediaQueryListEvent) => {
      setCollapsed(event.matches);
      if (event.matches) setQuery("");
    };
    panelMedia.addEventListener("change", onPanelChange);
    return () => {
      panelMedia.removeEventListener("change", onPanelChange);
    };
  }, []);

  const trimmedQuery = query.trim();
  const filteredGroups = useMemo(
    () =>
      NAV.map((g) => ({
        ...g,
        items: g.items
          .filter((i) => !i.requiresPermission || permissions.includes(i.requiresPermission))
          .filter((i) => !trimmedQuery || i.title.includes(trimmedQuery)),
      })).filter((g) => g.items.length > 0),
    [trimmedQuery, permissions],
  );
  const hasResults = filteredGroups.some((g) => g.items.length > 0);

  function toggleGroup(id: string) {
    setOpenGroups((prev) => {
      const next = new Set(prev);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });
  }

  function handleSelect(item: NavItem) {
    openTab({
      navType: item.navType,
      page: item.page,
      kind: item.kind,
      title: item.title,
      pinned: item.pinned,
      payload: item.payload,
    });
  }

  function toggleCollapsed() {
    setCollapsed((c) => {
      if (c) return false;
      setQuery("");
      return true;
    });
  }

  return (
    <aside
      className={`flex flex-none flex-col border-s border-(--edge) bg-(--slate) transition-[width] duration-200 ${
        collapsed ? "w-12 sm:w-14" : "w-[min(250px,82vw)]"
      }`}
    >
      {!collapsed && (
        <div className="flex-none p-2.5">
          <div className="relative">
            <svg
              viewBox="0 0 24 24"
              fill="none"
              stroke="currentColor"
              strokeWidth="2"
              strokeLinecap="round"
              className="pointer-events-none absolute start-2.5 top-1/2 h-3.5 w-3.5 -translate-y-1/2 text-(--ice-3)"
            >
              <circle cx="11" cy="11" r="7" />
              <path d="M21 21l-4.3-4.3" />
            </svg>
            <input
              value={query}
              onChange={(e) => setQuery(e.target.value)}
              placeholder="جست‌وجوی منو..."
              aria-label="جست‌وجوی منو"
              className="w-full rounded-(--r) border border-(--edge-2) bg-(--fld) py-2 ps-8 pe-3 text-[12.5px] text-(--ice) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
            />
          </div>
        </div>
      )}

      <nav className="flex-1 overflow-y-auto overflow-x-hidden px-2 pb-3">
        {!hasResults ? (
          <div className="p-4 text-center text-[11.5px] text-(--ice-3)">موردی پیدا نشد</div>
        ) : (
          filteredGroups.map((g) => (
            <SidebarGroup
              key={g.id}
              group={g}
              isOpen={trimmedQuery ? true : openGroups.has(g.id)}
              collapsed={collapsed}
              query={trimmedQuery}
              activeNavType={activeNavType}
              badges={badges}
              onToggle={() => toggleGroup(g.id)}
              onSelect={handleSelect}
            />
          ))
        )}
      </nav>

      <div className="flex flex-none items-center gap-1.5 border-t border-(--edge) p-2">
        {!collapsed && <span className="flex-none pe-1 text-[10.5px] text-(--ice-3)">{versionLabel()}</span>}
        <button
          type="button"
          onClick={toggleCollapsed}
          title={collapsed ? "باز کردن منو" : "جمع کردن منو"}
          aria-label={collapsed ? "باز کردن منو" : "جمع کردن منو"}
          className="flex flex-1 items-center justify-center gap-1.5 rounded-(--r) border border-(--edge) py-2 text-[11.5px] text-(--ice-3) transition-colors hover:bg-(--hov) hover:text-(--ice)"
        >
          <svg
            viewBox="0 0 24 24"
            fill="none"
            stroke="currentColor"
            strokeWidth="2"
            strokeLinecap="round"
            strokeLinejoin="round"
            className="h-3.5 w-3.5"
          >
            <path d="M4 6h16M4 12h16M4 18h16" />
          </svg>
          {!collapsed && <span>جمع کردن</span>}
        </button>
      </div>
    </aside>
  );
}
