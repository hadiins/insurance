import { create } from "zustand";
import { api, ApiError, getActiveOrgId, getToken, setActiveOrgId, setToken } from "../../lib/api";
import { clearPersistedWorkspace } from "../../lib/sessionStorage";
import { emitDataChanged } from "../../lib/dataEvents";
import { queryClient } from "../../lib/queryClient";
import { clearSessionIdentity, isSessionExpiredResume, lastLoginMobile, rememberSession } from "../../lib/sessionExpiry";
import { useTabsStore } from "./tabsStore";

/** Ends the current workspace: the persisted tab list and drafts, the **in-memory** tabs store (a
 * logout does not reload the page, so without this the next user would land inside the previous
 * user's open records) and every cached server payload. */
function resetWorkspace(): void {
  clearPersistedWorkspace();
  useTabsStore.getState().reset();
  queryClient.clear();
}

export interface OrganizationMembership {
  organizationId: string;
  organizationName: string;
  roleName: string;
}

export interface AuthUser {
  userId: string;
  displayName: string;
  activeOrganizationId: string;
  permissions: string[];
  organizations: OrganizationMembership[];
}

interface LoginResponse {
  token: string | null;
  expiresInMinutes: number;
  twoFactorRequired?: boolean;
  trustedDeviceToken?: string | null;
}

interface SessionGrant {
  token: string;
  expiresInMinutes: number;
}

/** The password was accepted and an SMS code is now needed to finish logging in. */
export class TwoFactorRequiredError extends Error {
  constructor() {
    super("کد تأیید به شمارهٔ همراه شما پیامک شد.");
    this.name = "TwoFactorRequiredError";
  }
}

const TRUSTED_DEVICE_PREFIX = "aqsat_trusted_device:";

async function submitLogin(
  mobile: string,
  password: string,
  otpCode: string | null,
  rememberDevice: boolean,
): Promise<SessionGrant> {
  const key = TRUSTED_DEVICE_PREFIX + mobile;
  const response = await api.post<LoginResponse>("/auth/login", {
    mobile,
    password,
    otpCode,
    rememberDevice,
    trustedDeviceToken: localStorage.getItem(key),
  });
  if (response.twoFactorRequired || !response.token) {
    localStorage.removeItem(key);
    throw new TwoFactorRequiredError();
  }
  if (response.trustedDeviceToken) localStorage.setItem(key, response.trustedDeviceToken);
  return { token: response.token, expiresInMinutes: response.expiresInMinutes };
}

async function startSession(mobile: string, grant: SessionGrant, loadMe: () => Promise<void>): Promise<void> {
  // B12 — an expired session deliberately left the workspace in place for its owner to resume;
  // a DIFFERENT mobile logging in instead must never inherit those tabs and drafts.
  if (isSessionExpiredResume() && lastLoginMobile() !== mobile) {
    resetWorkspace();
  }
  rememberSession(mobile, grant.expiresInMinutes);
  setToken(grant.token);
  await loadMe();
}

interface AuthState {
  user: AuthUser | null;
  /** "idle" before the initial /auth/me attempt on app load; "loading" while a request is in
   * flight; "ready" once we know either a user or that no session exists. Rendering must wait for
   * "ready" so a stored-but-expired token doesn't flash the app before bouncing to login. */
  status: "idle" | "loading" | "ready";
  error: string | null;
  login: (mobile: string, password: string) => Promise<void>;
  verifyLoginCode: (mobile: string, password: string, code: string, rememberDevice: boolean) => Promise<void>;
  logout: () => void;
  loadMe: () => Promise<void>;
  switchOrganization: (organizationId: string) => Promise<void>;
}

export const useAuthStore = create<AuthState>((set, get) => ({
  user: null,
  status: "idle",
  error: null,

  login: async (mobile, password) => {
    set({ error: null });
    const grant = await submitLogin(mobile, password, null, false);
    await startSession(mobile, grant, get().loadMe);
  },

  verifyLoginCode: async (mobile, password, code, rememberDevice) => {
    set({ error: null });
    const grant = await submitLogin(mobile, password, code, rememberDevice);
    await startSession(mobile, grant, get().loadMe);
  },

  logout: () => {
    setToken(null);
    setActiveOrgId(null);
    resetWorkspace();
    clearSessionIdentity();
    set({ user: null, status: "ready", error: null });
  },

  loadMe: async () => {
    if (!getToken()) {
      set({ user: null, status: "ready" });
      return;
    }

    set({ status: "loading" });
    try {
      const me = await api.get<AuthUser>("/auth/me");
      // Persist whichever org actually resolved (server defaults to the caller's first
      // membership when X-Organization-Id was absent) so the next request stays consistent.
      setActiveOrgId(getActiveOrgId() ?? me.activeOrganizationId);
      set({ user: me, status: "ready", error: null });
    } catch (err) {
      setToken(null);
      setActiveOrgId(null);
      set({
        user: null,
        status: "ready",
        error: err instanceof ApiError ? err.message : "خطا در دریافت اطلاعات کاربر",
      });
    }
  },

  switchOrganization: async (organizationId) => {
    setActiveOrgId(organizationId);
    // Everything on screen belongs to the agency we just left: drop the tab workspace and the
    // cached server state, then tell the still-mounted pages to refetch under the new
    // X-Organization-Id (most pages load once on mount, so without this they keep old rows).
    resetWorkspace();
    emitDataChanged();
    await get().loadMe();
  },
}));
