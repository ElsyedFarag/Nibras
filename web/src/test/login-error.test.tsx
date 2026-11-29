import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AuthProvider } from "../auth";
import { Login } from "../pages/Auth";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

// المسار الحقيقي: AuthProvider + api.ts مع fetch وهمي (بلا محاكاة للوحدات)
describe("Login error path", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  it("shows the server message and does not navigate", async () => {
    fetchMock.mockImplementation(async (url: string) =>
      url.endsWith("/auth/refresh")
        ? json(401, { statusCode: 401, message: "الجلسة منتهية.", errors: [] })
        : json(401, { statusCode: 401, message: "بيانات الدخول غير صحيحة.", errors: [{ code: "INVALID_CREDENTIALS", message: "x" }] }));

    render(<MemoryRouter><AuthProvider><Login /></AuthProvider></MemoryRouter>);
    await userEvent.type(screen.getByLabelText(/الجوال أو البريد/), "a@b.sa");
    await userEvent.type(screen.getByLabelText("كلمة المرور"), "wrong");
    await userEvent.click(screen.getByRole("button", { name: "تسجيل الدخول" }));

    expect(await screen.findByRole("alert")).toHaveTextContent("بيانات الدخول غير صحيحة.");
    const loginCall = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/auth/login"));
    expect(JSON.parse(loginCall![1].body)).toEqual({ identifier: "a@b.sa", password: "wrong" });
  });
});

describe("Login with two-factor", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  it("asks for the code, then sends it with the credentials", async () => {
    let attempt = 0;
    fetchMock.mockImplementation(async (url: string) => {
      if (url.endsWith("/auth/refresh")) return json(401, { statusCode: 401, message: "x", errors: [] });
      attempt++;
      return attempt === 1
        ? json(401, { statusCode: 401, message: "أدخل رمز المصادقة الثنائية.", errors: [{ code: "TWO_FACTOR_REQUIRED", message: "x", field: "twoFactorCode" }] })
        : json(200, { accessToken: "t", expiresAtUtc: "", user: { id: "u", displayName: "م", roles: ["Admin"] }, consentRequired: false });
    });

    render(<MemoryRouter><AuthProvider><Login /></AuthProvider></MemoryRouter>);
    await userEvent.type(screen.getByLabelText(/الجوال أو البريد/), "admin@nibras.test");
    await userEvent.type(screen.getByLabelText("كلمة المرور"), "Passw0rd123");
    await userEvent.click(screen.getByRole("button", { name: "تسجيل الدخول" }));

    const codeInput = await screen.findByLabelText(/رمز المصادقة الثنائية/);
    expect(screen.queryByRole("alert")).toBeNull();
    await userEvent.type(codeInput, "123456");
    await userEvent.click(screen.getByRole("button", { name: "تسجيل الدخول" }));

    const calls = fetchMock.mock.calls.filter(c => String(c[0]).endsWith("/auth/login"));
    expect(calls).toHaveLength(2);
    expect(JSON.parse(calls[1][1].body)).toMatchObject({ twoFactorCode: "123456" });
  });
});
