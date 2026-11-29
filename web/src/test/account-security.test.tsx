import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AuthProvider } from "../auth";
import { Account } from "../pages/Account";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const profile = {
  id: "u1", fullName: "سارة محمد", displayName: "سارة", gender: "Female", dateOfBirth: "2001-05-14", cityId: null, locale: "ar",
  email: "sara@example.com", phoneNumber: null, roles: ["Student"], primaryContact: "Email", emailVerified: true, phoneVerified: false
};

describe("Account security page", () => {
  const fetchMock = vi.fn();
  let tf: { isStaff: boolean; enabled: boolean; required: boolean; canDisable: boolean };
  let calls: { method: string; url: string; body: unknown }[];
  let p: Record<string, unknown>;

  beforeEach(() => {
    vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset();
    tf = { isStaff: false, enabled: false, required: false, canDisable: false }; calls = []; p = profile;
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      const u = String(url);
      if (u.endsWith("/auth/refresh")) return json(200, { accessToken: "t", expiresAtUtc: "2030-01-01T00:00:00Z", consentRequired: false, user: { id: "u1", displayName: "سارة", roles: ["Student"] } });
      if (u.endsWith("/me/two-factor/disable")) {
        calls.push({ method: "POST", url: u, body: JSON.parse(String(init?.body)) });
        tf = { ...tf, enabled: false, canDisable: false };
        return new Response(null, { status: 204 });
      }
      if (u.endsWith("/me/two-factor")) return json(200, tf);
      if (u.endsWith("/me/profile")) return json(200, p);
      if (u.includes("/me/referral")) return json(200, { code: "X", link: "x", invited: 0 });
      return json(200, []);
    });
  });
  afterEach(() => vi.unstubAllGlobals());

  const open = () => render(<MemoryRouter><AuthProvider><Account /></AuthProvider></MemoryRouter>);

  it("shows account type and prefilled gender and birth date", async () => {
    open();
    expect(await screen.findByText("نوع الحساب")).toBeInTheDocument();
    expect(screen.getByText("طالب")).toBeInTheDocument();
    await waitFor(() => expect(screen.getByLabelText("النوع")).toHaveValue("Female"));
    expect(screen.getByLabelText("تاريخ الميلاد")).toHaveValue("2001-05-14");
  });

  it("leaves the fields empty when missing and does not send them", async () => {
    p = { ...profile, gender: null, dateOfBirth: null };
    let put: unknown = null;
    const base = fetchMock.getMockImplementation()!;
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (String(url).endsWith("/me/profile") && init?.method === "PUT") { put = JSON.parse(String(init.body)); return json(200, p); }
      return base(url, init);
    });
    open();
    expect(await screen.findByLabelText("تاريخ الميلاد")).toHaveValue("");
    expect(screen.getByLabelText("النوع")).toHaveValue("");
    await userEvent.setup().click(screen.getByRole("button", { name: "حفظ" }));
    await waitFor(() => expect(put).not.toBeNull());
    expect(put).not.toHaveProperty("gender");
    expect(put).not.toHaveProperty("dateOfBirth");
  });

  it("saves an edited gender and birth date", async () => {
    let put: Record<string, unknown> | null = null;
    const base = fetchMock.getMockImplementation()!;
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (String(url).endsWith("/me/profile") && init?.method === "PUT") { put = JSON.parse(String(init.body)); return json(200, p); }
      return base(url, init);
    });
    open();
    const user = userEvent.setup();
    await user.selectOptions(await screen.findByLabelText("النوع"), "Male");
    const dob = screen.getByLabelText("تاريخ الميلاد");
    await user.clear(dob); await user.type(dob, "1990-03-09");
    await user.click(screen.getByRole("button", { name: "حفظ" }));
    await waitFor(() => expect(put).toMatchObject({ gender: "Male", dateOfBirth: "1990-03-09" }));
  });

  it("offers a customer to enable two-factor", async () => {
    open();
    expect(await screen.findByRole("button", { name: "تفعيل المصادقة الثنائية" })).toBeInTheDocument();
    expect(screen.getByText("غير مفعّلة")).toBeInTheDocument();
  });

  it("disables two-factor only with password and the app code", async () => {
    tf = { isStaff: false, enabled: true, required: false, canDisable: true };
    open();
    const user = userEvent.setup();
    await user.click(await screen.findByRole("button", { name: "إلغاء المصادقة الثنائية" }));
    const submit = screen.getByRole("button", { name: "إلغاء المصادقة الثنائية" });
    expect(submit).toBeDisabled();
    await user.type(screen.getByLabelText("كلمة المرور"), "Str0ngPassw0rd");
    await user.click(screen.getAllByRole("textbox", { name: /الرمز الظاهر/ })[0]);
    await user.paste("123456");
    await user.click(screen.getByRole("button", { name: "إلغاء المصادقة الثنائية" }));
    await waitFor(() => expect(calls[0].body).toEqual({ password: "Str0ngPassw0rd", code: "123456" }));
    expect(await screen.findByText("غير مفعّلة")).toBeInTheDocument();
  });

  it("hides the disable button when two-factor is mandatory for staff", async () => {
    tf = { isStaff: true, enabled: true, required: true, canDisable: false };
    open();
    expect(await screen.findByText(/إلزامية لحسابات الإدارة/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "إلغاء المصادقة الثنائية" })).toBeNull();
  });
});
