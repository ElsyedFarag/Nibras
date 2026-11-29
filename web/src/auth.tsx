import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from "react";
import { api, refreshSession, setAccessToken, setSessionLostHandler } from "./api";
import type { LoginResponse, UserSummary } from "./types";

interface AuthState {
  user: UserSummary | null; ready: boolean;
  login: (identifier: string, password: string, twoFactorCode?: string) => Promise<void>;
  logout: () => Promise<void>;
}
const Ctx = createContext<AuthState | null>(null);

export function AuthProvider({ children }: { children: ReactNode }) {
  const [user, setUser] = useState<UserSummary | null>(null);
  const [ready, setReady] = useState(false);

  useEffect(() => {
    setSessionLostHandler(() => setUser(null));
    refreshSession().then(r => setUser(r?.user ?? null)).finally(() => setReady(true));
    return () => setSessionLostHandler(null);
  }, []);

  const login = useCallback(async (identifier: string, password: string, twoFactorCode?: string) => {
    const body = twoFactorCode ? { identifier, password, twoFactorCode } : { identifier, password };
    const r = await api<LoginResponse>("POST", "/auth/login", body, { anonymous: true });
    setAccessToken(r.accessToken);
    setUser(r.user);
  }, []);

  const logout = useCallback(async () => {
    try { await api("POST", "/auth/logout", {}, { anonymous: true }); } finally { setAccessToken(null); setUser(null); }
  }, []);

  const value = useMemo(() => ({ user, ready, login, logout }), [user, ready, login, logout]);
  return <Ctx.Provider value={value}>{children}</Ctx.Provider>;
}

export function useAuth() {
  const c = useContext(Ctx);
  if (!c) throw new Error("AuthProvider missing");
  return c;
}
/** الدور الثابت المعني أو صلاحية دقيقة يحملها دور مخصص (FR-ADM-09). المدير يملك كل صلاحيات الإدارة الثابتة. */
export const can = (u: UserSummary | null, perm: string, ...roles: string[]) =>
  !!u && (u.roles.some(r => roles.includes(r)) || !!u.permissions?.includes(perm));
export const isCustomer = (u: UserSummary | null) => !!u && (u.roles.includes("Student") || u.roles.includes("Parent"));
