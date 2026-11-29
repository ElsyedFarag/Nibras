import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ForgotPassword, ResetPassword } from "../pages/Recover";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

describe("Password recovery", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); fetchMock.mockResolvedValue(json(200, {})); });
  afterEach(() => vi.unstubAllGlobals());

  it("requests a reset code with the trimmed identifier", async () => {
    render(<MemoryRouter><ForgotPassword /></MemoryRouter>);
    await userEvent.type(screen.getByLabelText(/الجوال أو البريد/), "  a@b.sa ");
    await userEvent.click(screen.getByRole("button", { name: "إرسال رمز الاستعادة" }));
    const call = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/auth/forgot-password"));
    expect(JSON.parse(call![1].body)).toEqual({ identifier: "a@b.sa", captchaToken: null });
  });

  it("submits code and new password", async () => {
    render(<MemoryRouter><ResetPassword /></MemoryRouter>);
    await userEvent.type(screen.getByLabelText(/الجوال أو البريد/), "a@b.sa");
    await userEvent.type(screen.getByLabelText("رمز التحقق"), "123456");
    await userEvent.type(screen.getByLabelText("كلمة المرور الجديدة"), "NewPass#2026");
    await userEvent.click(screen.getByRole("button", { name: "تغيير كلمة المرور" }));
    const call = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/auth/reset-password"));
    expect(JSON.parse(call![1].body)).toEqual({ identifier: "a@b.sa", code: "123456", newPassword: "NewPass#2026" });
  });
});
