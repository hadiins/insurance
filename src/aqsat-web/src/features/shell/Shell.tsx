import { useEffect } from "react";
import { useTabsStore } from "../../app/store/tabsStore";
import { useAuthStore } from "../../app/store/authStore";
import { todayJalaliLongDisplay } from "../../lib/jalali";
import { Sidebar } from "./Sidebar";
import { StatusBar } from "./StatusBar";
import { TabBar } from "./TabBar";
import { Stage } from "./Stage";
import { ConfirmCloseDialog } from "./ConfirmCloseDialog";
import { ThemeToggle } from "./ThemeToggle";
import { ThemePalettePicker } from "./ThemePalettePicker";
import { Toast } from "./Toast";
import { CommandPalette } from "./CommandPalette";
import { NotificationBell } from "./NotificationBell";
import { CreditChip } from "./CreditChip";
import { MaintenanceBanner } from "../platform/MaintenanceBanner";
import { SessionExpiryBanner } from "./SessionExpiryBanner";

export function Shell() {
  const tabs = useTabsStore((s) => s.tabs);
  const activeKey = useTabsStore((s) => s.activeKey);
  const openTab = useTabsStore((s) => s.openTab);
  const closeTab = useTabsStore((s) => s.closeTab);
  const cycleNext = useTabsStore((s) => s.cycleNext);

  const user = useAuthStore((s) => s.user);
  const logout = useAuthStore((s) => s.logout);
  const switchOrganization = useAuthStore((s) => s.switchOrganization);

  // The pinned landing tab is (re)opened whenever the workspace is empty — on mount, and after a
  // logout / organization switch resets it. The pinned tab cannot be closed, so tabs.length reaching
  // 0 otherwise only happens on that reset; this keeps «امروز» as the single tab afterwards instead
  // of leaving the stage on «تبی باز نیست».
  useEffect(() => {
    if (tabs.length > 0) return;
    // A marketer-only login (Marketer.SelfView, no Policy.Read) cannot use «امروز» — their
    // landing tab is their own panel instead of a pinned tab full of 403s.
    if (user?.permissions.includes("Marketer.SelfView") && !user.permissions.includes("Policy.Read")) {
      openTab({ navType: "marketer-panel", page: "marketer-panel", kind: "singleton", title: "پنل بازاریاب", pinned: true });
    } else {
      openTab({ navType: "today", page: "today", kind: "singleton", title: "امروز", pinned: true });
    }
  }, [tabs.length, user, openTab]);

  useEffect(() => {
    function onKeyDown(e: KeyboardEvent) {
      if (!e.ctrlKey) return;
      if (e.key === "w") {
        e.preventDefault();
        if (activeKey) closeTab(activeKey);
      } else if (e.key === "Tab") {
        e.preventDefault();
        cycleNext();
      }
    }
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [activeKey, closeTab, cycleNext]);

  const activeOrg = user?.organizations.find((o) => o.organizationId === user.activeOrganizationId);

  return (
    <div className="flex h-full min-h-0 flex-col overflow-hidden">
      <MaintenanceBanner />
      <SessionExpiryBanner />
      {/* Wraps below `sm` instead of pushing the organization switch, the user and «خروج» off
          the screen: on a phone the actions land on a second line, both of them reachable. */}
      <div className="flex flex-none flex-wrap items-center gap-x-2 gap-y-1.5 border-b border-(--edge) bg-(--slate) px-2.5 py-2 sm:gap-x-3.5 sm:gap-y-2 sm:px-4 sm:py-2.5">
        <img src="/credix-logo.png" alt="Credix" className="brand-logo-light h-[23px] w-auto" />
        <img src="/credix-logo-light.png" alt="Credix" className="brand-logo-dark h-[23px] w-auto" />
        <span className="hidden text-[11.5px] text-(--ice-3) sm:inline">{todayJalaliLongDisplay()}</span>
        <span className="flex-1" />

        {/* Verification-credit counter (owner decision 2026-10-13, change 1). Agency users only —
            the platform owner GRANTS credits and never consumes them, so a balance chip in their
            header would read as noise. A failed balance read renders nothing (never a fake zero). */}
        {user && !user.permissions.includes("Platform.Owner") && <CreditChip />}

        <NotificationBell />
        <ThemeToggle />
        <ThemePalettePicker />

        {user && user.organizations.length > 1 ? (
          <select
            value={user.activeOrganizationId}
            onChange={(e) => switchOrganization(e.target.value)}
            className="rounded-(--r) border border-(--edge-2) bg-(--fld) px-2 py-1 text-[11.5px] text-(--ice-2) outline-none focus:border-(--mint) focus-visible:ring-2 focus-visible:ring-(--mint)/30"
          >
            {user.organizations.map((o) => (
              <option key={o.organizationId} value={o.organizationId}>
                {o.organizationName}
              </option>
            ))}
          </select>
        ) : (
          <span className="text-[11.5px] text-(--ice-3)">{activeOrg?.organizationName ?? ""}</span>
        )}

        {/* The organization switch already names the workspace, so the person's name is the one
            thing that gives way to the phone's width. */}
        <span className="hidden text-[11.5px] text-(--ice-3) md:inline">{user?.displayName}</span>

        <button
          type="button"
          onClick={logout}
          className="rounded-(--r) border border-(--edge) px-2.5 py-1.5 text-[11.5px] text-(--ice-3) transition-colors hover:bg-(--hov) hover:text-(--ice)"
        >
          خروج
        </button>
      </div>

      <div className="flex min-h-0 flex-1">
        <Sidebar />
        <div className="flex min-h-0 min-w-0 flex-1 flex-col">
          <TabBar />
          <Stage />
        </div>
      </div>

      <StatusBar />

      <ConfirmCloseDialog />
      <Toast />
      <CommandPalette />
    </div>
  );
}
