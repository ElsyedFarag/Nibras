import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { Register } from "../pages/Auth";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

describe("Referral code on register", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); fetchMock.mockResolvedValue(json(202, {})); });
  afterEach(() => vi.unstubAllGlobals());

  async function fill() {
    await userEvent.type(screen.getByLabelText("الاسم الكامل"), "سارة أحمد");
    await userEvent.type(screen.getByLabelText(/الجوال \(\+9665…\) أو البريد/), "+966512345678");
    await userEvent.type(screen.getByLabelText(/كلمة المرور/), "Passw0rd#2026");
    await userEvent.click(screen.getByRole("checkbox"));
    await userEvent.click(screen.getByRole("button", { name: "إنشاء الحساب" }));
  }
  const body = () => JSON.parse(fetchMock.mock.calls.find(c => String(c[0]).endsWith("/auth/register"))![1].body);

  it("prefills the code from the ?ref= link and sends it", async () => {
    render(<MemoryRouter initialEntries={["/register?ref=ABCD2345"]}><Register /></MemoryRouter>);
    expect(screen.getByLabelText(/كود دعوة/)).toHaveValue("ABCD2345");
    await fill();
    expect(body().referralCode).toBe("ABCD2345");
  });

  it("sends null when no code is entered", async () => {
    render(<MemoryRouter initialEntries={["/register"]}><Register /></MemoryRouter>);
    await fill();
    expect(body().referralCode).toBeNull();
  });
});
