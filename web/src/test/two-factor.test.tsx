import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { TwoFactorSetup } from "../pages/TwoFactorSetup";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

describe("Two-factor setup", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  it("shows the key after the password step and enables with the app code", async () => {
    fetchMock.mockImplementation(async (url: string) =>
      String(url).endsWith("/auth/two-factor/setup") ? json(200, { sharedKey: "ABCD2345", otpAuthUri: "otpauth://totp/Nibras:x" }) : new Response(null, { status: 204 }));
    render(<MemoryRouter><TwoFactorSetup /></MemoryRouter>);
    await userEvent.type(screen.getByLabelText("الجوال أو البريد الإلكتروني"), " staff@example.sa ");
    await userEvent.type(screen.getByLabelText("كلمة المرور"), "Str0ngPassw0rd");
    await userEvent.click(screen.getByRole("button", { name: "بدء الإعداد" }));
    expect(await screen.findByText("ABCD2345")).toBeInTheDocument();

    await userEvent.type(screen.getByLabelText("الرمز الظاهر في التطبيق"), "123456");
    await userEvent.click(screen.getByRole("button", { name: "تأكيد وتفعيل" }));
    expect(await screen.findByText(/تم التفعيل/)).toBeInTheDocument();

    const enable = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/auth/two-factor/enable"));
    expect(JSON.parse(enable![1].body)).toEqual({ identifier: "staff@example.sa", password: "Str0ngPassw0rd", code: "123456" });
  });
});
