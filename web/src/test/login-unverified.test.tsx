import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AuthProvider } from "../auth";
import { Login, VerifyOtp } from "../pages/Auth";

const json = (status: number, body: unknown) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

describe("Login of an account that was never verified", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  function setup(resendStatus = 200) {
    fetchMock.mockImplementation(async (url: string) => {
      if (url.endsWith("/auth/refresh")) return json(401, { statusCode: 401, message: "x", errors: [] });
      if (url.endsWith("/auth/login")) return json(403, { statusCode: 403, message: "الحساب غير مفعّل. أكمل التحقق برمز OTP.", errors: [{ code: "ACCOUNT_NOT_VERIFIED", message: "x" }] });
      if (url.endsWith("/auth/resend-otp")) return resendStatus === 200 ? json(200, { message: "ok" }) : json(429, { statusCode: 429, message: "كثير", errors: [] });
      return json(200, {});
    });
    render(
      <MemoryRouter initialEntries={["/login"]}>
        <AuthProvider>
          <Routes><Route path="/login" element={<Login />} /><Route path="/verify" element={<VerifyOtp />} /></Routes>
        </AuthProvider>
      </MemoryRouter>
    );
  }
  const fill = async () => {
    await userEvent.type(screen.getByLabelText(/الجوال أو البريد/), "new@example.sa");
    await userEvent.type(screen.getByLabelText("كلمة المرور"), "Right-pass-1");
    await userEvent.click(screen.getByRole("button", { name: "تسجيل الدخول" }));
  };

  it("sends a fresh code and lands on the verification page with an explanation", async () => {
    setup();
    await fill();
    expect(await screen.findByRole("heading", { name: "تأكيد الحساب" })).toBeInTheDocument();
    expect(screen.getByText(/حسابك غير مفعّل بعد\. أرسلنا إليك رمز تحقق جديدًا/)).toBeInTheDocument();
    const resend = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/auth/resend-otp"));
    expect(JSON.parse(resend![1].body)).toEqual({ identifier: "new@example.sa" });
  });

  it("still lands on the verification page when sending the code fails, and says so", async () => {
    setup(429);
    await fill();
    expect(await screen.findByRole("heading", { name: "تأكيد الحساب" })).toBeInTheDocument();
    expect(screen.getByText(/أدخل الرمز الذي وصلك سابقًا، أو اطلب رمزًا جديدًا/)).toBeInTheDocument();
  });
});
