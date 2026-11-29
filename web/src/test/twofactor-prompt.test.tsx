import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { TwoFactorPrompt } from "../twofactor";

let user: { id: string; displayName: string; roles: string[]; permissions?: string[] | null } | null;
const logout = vi.fn();
vi.mock("../auth", () => ({ useAuth: () => ({ user, logout }) }));

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
const admin = { id: "a1", displayName: "المدير", roles: ["Admin"] };

describe("Two-factor invitation for staff", () => {
  const fetchMock = vi.fn();
  let status: { isStaff: boolean; enabled: boolean; required: boolean };
  beforeEach(() => {
    sessionStorage.clear(); localStorage.clear(); logout.mockReset().mockResolvedValue(undefined);
    status = { isStaff: true, enabled: false, required: false };
    user = admin;
    vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset();
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      const u = String(url);
      if (u.endsWith("/me/two-factor/setup")) return json(200, { sharedKey: "JBSWY3DPEHPK3PXP", otpAuthUri: "otpauth://totp/Nibras:admin?secret=JBSWY3DPEHPK3PXP&issuer=Nibras&digits=6" });
      if (u.endsWith("/me/two-factor/enable")) return new Response(null, { status: 204 });
      if (u.endsWith("/me/two-factor") && (!init || !init.method || init.method === "GET")) return json(200, status);
      return json(404, {});
    });
  });
  afterEach(() => vi.unstubAllGlobals());

  const mount = () => render(<MemoryRouter><TwoFactorPrompt /></MemoryRouter>);

  it("offers two-factor to an admin who has not enabled it", async () => {
    mount();
    expect(await screen.findByRole("dialog", { name: "عزّز أمان حسابك" })).toBeInTheDocument();
    expect(screen.getByText(/اختياري/)).toBeInTheDocument();
  });

  it("stays quiet when it is already enabled, for customers, and when signed out", async () => {
    status.enabled = true; mount();
    await waitFor(() => expect(fetchMock).toHaveBeenCalled());
    expect(screen.queryByRole("dialog")).toBeNull();

    fetchMock.mockClear(); user = { id: "s1", displayName: "طالب", roles: ["Student"] }; mount();
    user = null; mount();
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it("'later' hides it for this session and 'never' for this browser", async () => {
    const first = mount();
    await userEvent.click(await screen.findByRole("button", { name: "لاحقًا" }));
    expect(screen.queryByRole("dialog")).toBeNull();
    first.unmount(); fetchMock.mockClear(); mount();
    expect(fetchMock).not.toHaveBeenCalled();

    sessionStorage.clear(); fetchMock.mockClear();
    mount();
    await userEvent.click(await screen.findByRole("button", { name: /لا تذكّرني/ }));
    expect(localStorage.getItem("nibras:2fa-never:a1")).toBe("1");
  });

  it("walks through password, QR and key, then confirms with the app code and signs out", async () => {
    mount();
    await userEvent.click(await screen.findByRole("button", { name: "تفعيل الآن" }));
    await userEvent.type(screen.getByLabelText("كلمة المرور"), "Str0ngPassw0rd");
    await userEvent.click(screen.getByRole("button", { name: "متابعة" }));

    expect(await screen.findByRole("img", { name: /باركود/ })).toBeInTheDocument();
    expect(screen.getByText("JBSW Y3DP EHPK 3PXP")).toBeInTheDocument();

    await userEvent.type(screen.getByLabelText("الرمز الظاهر في التطبيق"), "123456");
    await userEvent.click(screen.getByRole("button", { name: "تأكيد وتفعيل" }));

    await waitFor(() => expect(logout).toHaveBeenCalled());
    const enable = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/me/two-factor/enable"));
    expect(JSON.parse(enable![1].body)).toEqual({ password: "Str0ngPassw0rd", code: "123456" });
  });

  it("shows the server error and keeps the form when the password is wrong", async () => {
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) =>
      String(url).endsWith("/me/two-factor/setup") ? json(400, { message: "كلمة المرور غير صحيحة.", errors: [{ code: "VALIDATION_FAILED", message: "كلمة المرور غير صحيحة.", field: "password" }] })
        : String(url).endsWith("/me/two-factor") && (!init?.method || init.method === "GET") ? json(200, status) : json(404, {}));
    mount();
    await userEvent.click(await screen.findByRole("button", { name: "تفعيل الآن" }));
    await userEvent.type(screen.getByLabelText("كلمة المرور"), "bad");
    await userEvent.click(screen.getByRole("button", { name: "متابعة" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("كلمة المرور غير صحيحة.");
    expect(screen.queryByRole("img", { name: /باركود/ })).toBeNull();
  });
});
