import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { Account } from "../pages/Account";

vi.mock("../auth", () => ({ useAuth: () => ({ user: { id: "u", displayName: "أ", roles: ["Student"] } }) }));

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

describe("Privacy rights on the account page", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  it("files a data request and lists existing ones", async () => {
    const existing = { id: "r1", type: "Access", status: "Open", details: "x", createdAtUtc: "2026-11-01T00:00:00Z", dueAtUtc: "2026-12-01T00:00:00Z", isOverdue: false, resolutionNote: null, resolvedAtUtc: null };
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      const u = String(url);
      if (u.endsWith("/me/data-requests")) return init?.method === "POST" ? json(201, existing) : json(200, [existing]);
      if (u.endsWith("/me/profile")) return json(200, { id: "u", fullName: "أ", displayName: "أ", gender: null, cityId: null, locale: "ar", email: null, phoneNumber: "+966500000000", roles: ["Student"] });
      return json(200, []);
    });
    render(<MemoryRouter><Account /></MemoryRouter>);
    expect(await screen.findByText(/اطلاع على بياناتي/, { selector: "strong" })).toBeInTheDocument();

    await userEvent.selectOptions(screen.getByLabelText("نوع الطلب"), "Correction");
    await userEvent.type(screen.getByLabelText("التفاصيل"), "تصحيح الاسم");
    await userEvent.click(screen.getByRole("button", { name: "إرسال الطلب" }));

    expect(await screen.findByText(/تم استلام طلبك/)).toBeInTheDocument();
    const post = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/me/data-requests") && c[1]?.method === "POST");
    expect(JSON.parse(post![1].body)).toEqual({ type: "Correction", details: "تصحيح الاسم" });
  });
});
