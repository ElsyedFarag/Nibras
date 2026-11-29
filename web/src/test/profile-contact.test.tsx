import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AuthProvider } from "../auth";
import { ProfilePage } from "../pages/Profile";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const base = {
  id: "u1", fullName: "سارة محمد", displayName: "سارة", gender: null, cityId: null, locale: "ar",
  roles: ["Student"], hasAvatar: false, avatarVersion: null
};

describe("Secondary contact in profile", () => {
  const fetchMock = vi.fn();
  let profile: Record<string, unknown>;
  let calls: { method: string; url: string; body: unknown }[];

  const setup = (p: Record<string, unknown>, extra?: (u: string, init?: RequestInit) => Response | null) => {
    profile = { ...base, ...p }; calls = [];
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      const u = String(url);
      if (u.endsWith("/auth/refresh")) return json(200, { accessToken: "t", expiresAtUtc: "2030-01-01T00:00:00Z", consentRequired: false, user: { id: "u1", displayName: "سارة", roles: ["Student"] } });
      if (u.includes("/me/contact")) {
        calls.push({ method: init?.method ?? "GET", url: u, body: init?.body ? JSON.parse(String(init.body)) : null });
        const r = extra?.(u, init); if (r) return r;
      }
      if (u.endsWith("/me/profile")) return json(200, profile);
      if (u.endsWith("/cities")) return json(200, []);
      return json(200, {});
    });
  };
  const open = async () => {
    render(<MemoryRouter><AuthProvider><ProfilePage /></AuthProvider></MemoryRouter>);
    await screen.findByText("وسائل التواصل");
  };

  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  it("email user can add a phone, then verify it with the code", async () => {
    setup({ email: "sara@example.com", phoneNumber: null, primaryContact: "Email", emailVerified: true, phoneVerified: false }, (u, init) => {
      if (u.endsWith("/me/contact") && init?.method === "PUT") {
        profile = { ...profile, phoneNumber: "+966512345678", phoneVerified: false };
        return json(200, { primaryContact: "Email", secondary: "+966512345678", secondaryVerified: false, maskedSecondary: "+966••••••78", message: "ok" });
      }
      if (u.endsWith("/me/contact/verify")) {
        profile = { ...profile, phoneVerified: true };
        return json(200, { primaryContact: "Email", secondary: "+966512345678", secondaryVerified: true, maskedSecondary: "x", message: "ok" });
      }
      return null;
    });
    await open();
    const user = userEvent.setup();
    await user.click(screen.getByRole("button", { name: "إضافة رقم الجوال" }));
    await user.type(screen.getByLabelText("رقم الجوال"), "0512345678");
    await user.click(screen.getByRole("button", { name: "إرسال رمز التحقق" }));
    await waitFor(() => expect(calls[0]).toMatchObject({ method: "PUT", body: { identifier: "0512345678" } }));
    expect(await screen.findByText("غير موثّق")).toBeInTheDocument();

    await user.click(screen.getAllByRole("textbox", { name: /رمز التحقق/ })[0]);
    await user.paste("123456");
    await user.click(screen.getByRole("button", { name: "تأكيد" }));
    await waitFor(() => expect(calls.some(c => c.url.endsWith("/verify") && (c.body as { code: string }).code === "123456")).toBe(true));
    await waitFor(() => expect(screen.queryByText("غير موثّق")).toBeNull());
  });

  it("phone user is offered an email field instead", async () => {
    setup({ email: null, phoneNumber: "+966512345678", primaryContact: "Phone", emailVerified: false, phoneVerified: true });
    await open();
    expect(screen.getByRole("button", { name: "إضافة البريد الإلكتروني" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "إضافة رقم الجوال" })).toBeNull();
  });

  it("shows the server message when SMS is unavailable", async () => {
    setup({ email: "sara@example.com", phoneNumber: null, primaryContact: "Email", emailVerified: true, phoneVerified: false }, (u, init) =>
      u.endsWith("/me/contact") && init?.method === "PUT"
        ? json(503, { code: "CHANNEL_UNAVAILABLE", message: "خدمة الرسائل النصية غير متاحة حاليًا، فتعذّر إرسال رمز التحقق إلى الجوال. حاول لاحقًا.", errors: [] })
        : null);
    await open();
    const user = userEvent.setup();
    await user.click(screen.getByRole("button", { name: "إضافة رقم الجوال" }));
    await user.type(screen.getByLabelText("رقم الجوال"), "0512345678");
    await user.click(screen.getByRole("button", { name: "إرسال رمز التحقق" }));
    expect(await screen.findByText(/خدمة الرسائل النصية غير متاحة/)).toBeInTheDocument();
  });

  it("can remove an unverified secondary contact", async () => {
    setup({ email: "sara@example.com", phoneNumber: "+966512345678", primaryContact: "Email", emailVerified: true, phoneVerified: false }, (u, init) => {
      if (u.endsWith("/me/contact") && init?.method === "DELETE") {
        profile = { ...profile, phoneNumber: null };
        return json(200, { primaryContact: "Email", secondary: null, secondaryVerified: false, maskedSecondary: null, message: "ok" });
      }
      return null;
    });
    await open();
    await userEvent.setup().click(screen.getByRole("button", { name: "حذف" }));
    await waitFor(() => expect(calls.some(c => c.method === "DELETE")).toBe(true));
    expect(await screen.findByRole("button", { name: "إضافة رقم الجوال" })).toBeInTheDocument();
  });
});
