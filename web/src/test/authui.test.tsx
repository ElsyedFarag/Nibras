import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { FavoriteButton, GuestPrompt, PasswordField, PasswordRules, identifierKind, maskIdentifier, pageReason, returnPath } from "../authui";
import { Login, Register } from "../pages/Auth";
import { ForgotPassword } from "../pages/Recover";
import { clock } from "../authui";
import { useState } from "react";

const h = vi.hoisted(() => ({ user: null as null | { id: string; roles: string[] } }));
vi.mock("../auth", () => ({
  useAuth: () => ({ user: h.user, login: vi.fn() }),
  isCustomer: (u: { roles: string[] } | null) => !!u && (u.roles.includes("Student") || u.roles.includes("Parent"))
}));

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

function Where() { const l = useLocation(); return <p data-testid="where">{l.pathname}|{JSON.stringify(l.state)}</p>; }

describe("helpers", () => {
  it("returns to the page you were on, but never to an auth page", () => {
    expect(returnPath({ pathname: "/bookings", search: "?status=Paid" })).toBe("/bookings?status=Paid");
    expect(returnPath({ pathname: "/login" })).toBe("/");
  });
  it("names the page being asked for, and detects phone vs email", () => {
    expect(pageReason("/bookings")).toBe("حجوزاتك");
    expect(pageReason("/zzz")).toBeUndefined();
    expect(identifierKind("a@b.sa")).toBe("email");
    expect(identifierKind("+966512345678")).toBe("phone");
    expect(identifierKind("abc")).toBeNull();
  });
  it("masks the middle of an identifier", () => {
    expect(maskIdentifier("+966512345678")).toBe("+96651•••••78");
    expect(maskIdentifier("sara@mail.com")).toBe("s•••@mail.com");
  });
});

describe("Password field and rules", () => {
  function Demo() { const [v, setV] = useState(""); return <><PasswordField label="كلمة المرور" value={v} onChange={setV} autoComplete="new-password" describedBy="r" /><PasswordRules value={v} id="r" /></>; }
  it("toggles visibility and ticks the rules as they are met", async () => {
    render(<Demo />);
    const input = screen.getByLabelText("كلمة المرور");
    expect(input).toHaveAttribute("type", "password");
    await userEvent.type(input, "Abcdefghi1");
    expect(screen.getByText(/10 أحرف فأكثر/).className).toBe("ok");
    expect(screen.getByText(/حرف كبير/).className).toBe("ok");
    await userEvent.click(screen.getByRole("button", { name: "إظهار" }));
    expect(input).toHaveAttribute("type", "text");
  });
});

describe("Guest prompt and favorite heart", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); h.user = null; });
  afterEach(() => vi.unstubAllGlobals());

  it("sends a guest to login and remembers the page to return to", async () => {
    render(<MemoryRouter initialEntries={["/teachers/t1?x=1"]}><Routes><Route path="/teachers/:id" element={<GuestPrompt title="سجّل الدخول لحجز هذه الحصة" />} /><Route path="/login" element={<Where />} /></Routes></MemoryRouter>);
    await userEvent.click(screen.getByRole("link", { name: "تسجيل الدخول" }));
    expect(screen.getByTestId("where").textContent).toContain('"from":"/teachers/t1?x=1"');
  });

  it("heart for a guest asks to sign in instead of calling the API", async () => {
    render(<MemoryRouter initialEntries={["/teachers/t1"]}><Routes><Route path="/teachers/:id" element={<FavoriteButton teacherId="t1" label />} /><Route path="/login" element={<Where />} /></Routes></MemoryRouter>);
    await userEvent.click(screen.getByRole("button", { name: "إضافة إلى المفضلة" }));
    expect(screen.getByTestId("where").textContent).toContain("/login|");
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it("heart for a customer loads the saved ids, fills, and toggles with PUT/DELETE", async () => {
    h.user = { id: "c-heart", roles: ["Student"] };
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) =>
      String(url).endsWith("/favorites/teachers/ids") ? json(["t1"]) : json({ teacherId: "t1", favorited: init?.method === "PUT" }));
    render(<MemoryRouter><FavoriteButton teacherId="t1" /></MemoryRouter>);
    const btn = await screen.findByRole("button", { name: "إزالة من المفضلة" });
    expect(btn).toHaveAttribute("aria-pressed", "true");
    await userEvent.click(btn);
    expect(await screen.findByRole("button", { name: "إضافة إلى المفضلة" })).toHaveAttribute("aria-pressed", "false");
    expect(fetchMock.mock.calls.some(c => c[1]?.method === "DELETE" && String(c[0]).endsWith("/favorites/teachers/t1"))).toBe(true);
  });

  it("heart is hidden for teachers and staff", () => {
    h.user = { id: "t", roles: ["Teacher"] };
    const { container } = render(<MemoryRouter><FavoriteButton teacherId="t1" /></MemoryRouter>);
    expect(container.querySelector(".fav-btn")).toBeNull();
  });
});

describe("Identity pages", () => {
  beforeEach(() => { h.user = null; });
  it("login explains why you were sent there", () => {
    render(<MemoryRouter initialEntries={[{ pathname: "/login", state: { from: "/bookings" } }]}><Login /></MemoryRouter>);
    expect(screen.getByRole("status")).toHaveTextContent("سجّل الدخول للوصول إلى حجوزاتك.");
  });
  it("login shows the notice after verification and prefills the identifier", () => {
    render(<MemoryRouter initialEntries={[{ pathname: "/login", state: { notice: "تم تأكيد حسابك بنجاح.", identifier: "a@b.sa" } }]}><Login /></MemoryRouter>);
    expect(screen.getByRole("status")).toHaveTextContent("تم تأكيد حسابك بنجاح.");
    expect(screen.getByLabelText(/الجوال أو البريد/)).toHaveValue("a@b.sa");
  });
  it("register shows the steps and live hint for the identifier", async () => {
    render(<MemoryRouter><Register /></MemoryRouter>);
    expect(screen.getByLabelText("مراحل إنشاء الحساب")).toHaveTextContent("تأكيد الحساب");
    await userEvent.type(screen.getByLabelText(/الجوال \(\+9665…\) أو البريد/), "a@b.sa");
    expect(screen.getByText(/بريد إلكتروني — سيصلك الرمز/)).toBeInTheDocument();
  });
});

describe("Too many attempts", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); h.user = null; });
  afterEach(() => vi.unstubAllGlobals());

  it("formats the wait as m:ss", () => { expect(clock(75)).toBe("1:15"); expect(clock(9)).toBe("0:09"); });

  it("shows the server message with the time, a live countdown, and disables the button meanwhile", async () => {
    fetchMock.mockImplementation(async () => json({
      statusCode: 429, message: "تجاوزت الحد المسموح من الطلبات. حاول بعد دقيقتين.", retryAfterSeconds: 75,
      errors: [{ code: "RATE_LIMITED", message: "تجاوزت الحد المسموح من الطلبات. حاول بعد دقيقتين." }]
    }, 429));
    render(<MemoryRouter><ForgotPassword /></MemoryRouter>);
    await userEvent.type(screen.getByLabelText(/الجوال أو البريد/), "a@b.sa");
    await userEvent.click(screen.getByRole("button", { name: "إرسال رمز الاستعادة" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("حاول بعد دقيقتين");
    expect(screen.getByText("1:15")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "إرسال رمز الاستعادة" })).toBeDisabled();
  });
});
