import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AuthProvider } from "../auth";
import { AdminFinance } from "../pages/AdminFinance";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const row = (extra: object = {}) => ({
  teacherId: "t1", teacherName: "الأستاذة نور", legalName: "نور اختبار", holderName: "نور اختبار", ibanLast4: "7519", status: "Pending",
  nameMatches: true, teacherApproved: true, identityApproved: true, reviewNote: null, updatedAtUtc: "2026-11-20T10:00:00Z", verifiedAtUtc: null, ...extra
});

describe("Bank account verification (finance)", () => {
  const fetchMock = vi.fn();
  let rows: object[]; let calls: { method: string; url: string; body: unknown }[];
  beforeEach(() => {
    vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); calls = []; rows = [row()];
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      const u = String(url);
      if (u.endsWith("/auth/refresh")) return json(200, { accessToken: "t", expiresAtUtc: "2030-01-01T00:00:00Z", consentRequired: false, user: { id: "f1", displayName: "المالية", roles: ["Finance"] } });
      if (u.includes("/admin/bank-accounts")) {
        calls.push({ method: init?.method ?? "GET", url: u, body: init?.body ? JSON.parse(String(init.body)) : null });
        if (u.endsWith("/details")) return json(200, { teacherId: "t1", holderName: "نور اختبار", legalName: "نور اختبار", iban: "SA0380000000608010167519" });
        if (u.endsWith("/verify")) { rows = []; return json(200, row({ status: "Verified" })); }
        if (u.endsWith("/reject")) { rows = []; return new Response(null, { status: 204 }); }
        return json(200, rows);
      }
      return json(200, { items: [], page: 1, pageSize: 15, totalCount: 0 });
    });
  });
  afterEach(() => vi.unstubAllGlobals());

  const open = async () => {
    render(<MemoryRouter initialEntries={["/admin/finance?tab=banks"]}><AuthProvider><AdminFinance /></AuthProvider></MemoryRouter>);
    await screen.findByText("الأستاذة نور");
  };

  it("lists pending accounts with name match and identity status", async () => {
    await open();
    expect(screen.getByText("الاسم مطابق")).toBeInTheDocument();
    expect(screen.getByText("الهوية معتمدة")).toBeInTheDocument();
    expect(screen.getByText(/7519/)).toBeInTheDocument();
  });

  it("reveals the full IBAN on demand and verifies after confirmation", async () => {
    await open();
    const user = userEvent.setup();
    await user.click(screen.getByRole("button", { name: "عرض الـIBAN كاملًا" }));
    expect(await screen.findByText("SA0380000000608010167519")).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "توثيق" })); // بلا مزوّد: التأكيد يُقبل تلقائيًا
    await waitFor(() => expect(calls.some(c => c.url.endsWith("/verify") && c.method === "POST")).toBe(true));
  });

  it("disables verification when identity is not approved", async () => {
    rows = [row({ identityApproved: false })];
    await open();
    expect(screen.getByRole("button", { name: "توثيق" })).toBeDisabled();
  });

  it("rejects with the written reason", async () => {
    await open();
    const user = userEvent.setup();
    await user.type(screen.getByLabelText(/ملاحظة/), "الحساب لا يخص المدرس");
    await user.click(screen.getByRole("button", { name: "رفض" }));
    await waitFor(() => expect(calls.find(c => c.url.endsWith("/reject"))?.body).toEqual({ note: "الحساب لا يخص المدرس" }));
  });
});
