import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AdminUsers } from "../pages/AdminUsers";

let roles = ["Admin"];
vi.mock("../auth", async () => {
  const actual = await vi.importActual<typeof import("../auth")>("../auth");
  return { ...actual, useAuth: () => ({ user: { id: "me", roles, permissions: [] }, ready: true }) };
});

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const user = (over: object) => ({ id: "u1", identifier: "0512345678", displayName: "سارة", roles: ["Student"], isSuspended: false, isVerified: true, twoFactorEnabled: false, createdAtUtc: "2030-01-01T10:00:00Z", ...over });
const counts = { total: 2, active: 1, suspended: 1, unverified: 0, staff: 1 };

describe("Admin users", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { roles = ["Admin"]; vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  const mount = () => render(<MemoryRouter><AdminUsers /></MemoryRouter>);
  const list = (items: object[]) => json(200, { page: { items, page: 1, pageSize: 20, totalCount: items.length }, counts });

  it("lists users with their status and counts", async () => {
    fetchMock.mockImplementation(async () => list([user({}), user({ id: "u2", displayName: "خالد", isSuspended: true })]));
    mount();
    expect(await screen.findByText("سارة")).toBeInTheDocument();
    expect(screen.getByText("خالد")).toBeInTheDocument();
    expect(screen.getAllByText("موقوف").length).toBeGreaterThan(0);
  });

  it("suspends only with a reason of at least 5 characters", async () => {
    fetchMock.mockImplementation(async (_u: string, init?: RequestInit) => init?.method === "PUT" ? json(200, {}) : list([user({})]));
    mount();
    await userEvent.click(await screen.findByRole("button", { name: "إيقاف" }));
    const confirm = screen.getByRole("button", { name: "تأكيد الإيقاف" });
    expect(confirm).toBeDisabled();
    await userEvent.type(screen.getByLabelText("سبب الإيقاف"), "مخالفة الشروط");
    await userEvent.click(confirm);
    const call = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/admin/users/u1/suspension"));
    expect(call![1].method).toBe("PUT");
    expect(JSON.parse(call![1].body)).toEqual({ suspended: true, reason: "مخالفة الشروط" });
  });

  it("reinstates a suspended user after confirmation", async () => {
    fetchMock.mockImplementation(async (_u: string, init?: RequestInit) => init?.method === "PUT" ? json(200, {}) : list([user({ isSuspended: true })]));
    mount();
    await userEvent.click(await screen.findByRole("button", { name: "إعادة التفعيل" }));
    await vi.waitFor(() => {
      const call = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/admin/users/u1/suspension"));
      expect(JSON.parse(call![1].body)).toEqual({ suspended: false });
    });
  });

  it("lets support unlock a locked account with a reason, but offers no suspend or sensitive actions", async () => {
    roles = ["Support"];
    fetchMock.mockImplementation(async (_u: string, init?: RequestInit) => init?.method === "POST" ? json(200, {}) : list([user({ lockedUntilUtc: "2030-01-01T10:15:00Z" })]));
    mount();
    expect(await screen.findByText("مقفل مؤقتًا")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "إيقاف" })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "مساعدة" }));
    const options = screen.getAllByRole("option").map(o => o.textContent);
    expect(options).toContain("فك القفل");
    expect(options).not.toContain("تفعيل الحساب يدويًا");
    expect(options).not.toContain("تغيير الجوال أو البريد");
    const run = screen.getByRole("button", { name: "تنفيذ" });
    expect(run).toBeDisabled();
    await userEvent.type(screen.getByLabelText("السبب"), "طلب عبر تذكرة");
    await userEvent.click(run);
    const call = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/admin/users/u1/unlock"));
    expect(call![1].method).toBe("POST");
    expect(JSON.parse(call![1].body)).toMatchObject({ reason: "طلب عبر تذكرة" });
  });

  it("hides help for staff accounts from support and shows sensitive actions to admins", async () => {
    roles = ["Support"];
    fetchMock.mockImplementation(async () => list([user({ roles: ["Finance"] })]));
    const first = mount();
    await screen.findByText("سارة");
    expect(screen.queryByRole("button", { name: "مساعدة" })).not.toBeInTheDocument();
    first.unmount();

    roles = ["Admin"];
    fetchMock.mockImplementation(async () => list([user({ isVerified: false })]));
    mount();
    await userEvent.click(await screen.findByRole("button", { name: "مساعدة" }));
    const options = screen.getAllByRole("option").map(o => o.textContent);
    expect(options).toEqual(expect.arrayContaining(["إعادة إرسال رمز التحقق", "تفعيل الحساب يدويًا", "تغيير الجوال أو البريد"]));
  });
});
