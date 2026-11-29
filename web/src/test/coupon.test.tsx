import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AdminFinance } from "../pages/AdminFinance";
import { TeacherPage } from "../pages/Teacher";

vi.mock("../auth", () => ({
  useAuth: () => ({ user: { id: "s1", roles: ["Student"] } }),
  isCustomer: () => true
}));

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const teacher = {
  id: "t1", displayName: "الأستاذة نور", bio: "مدرسة", experience: "5 سنوات", languages: ["ar"], gender: null, modes: "Online",
  ratingAverage: null, ratingCount: 0, isVerified: true, hasAvatar: false,
  offers: [{ subjectId: 1, subjectNameAr: "الرياضيات", stageId: 2, stageNameAr: "المتوسط", mode: "Online", price: 120, currency: "SAR", durationMinutes: 60 }]
};
const slot = { slotId: "s1", startUtc: "2030-01-01T10:00:00Z", endUtc: "2030-01-01T11:00:00Z", startLocal: "2030-01-01T13:00:00", endLocal: "2030-01-01T14:00:00", durationMinutes: 60, mode: "Online" };

describe("Coupon on the booking box", () => {
  const fetchMock = vi.fn();
  beforeEach(() => {
    vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset();
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      const u = String(url);
      if (init?.method === "POST" && u.endsWith("/bookings/coupon-preview")) {
        const body = JSON.parse(String(init.body));
        return String(body.code).toUpperCase() === "TEN10"
          ? json({ code: "TEN10", originalPrice: 120, discount: 12, finalPrice: 108, capped: false, currency: "SAR" })
          : json({ statusCode: 422, message: "الكوبون غير صالح أو منتهي.", errors: [{ code: "COUPON_INVALID", message: "الكوبون غير صالح أو منتهي.", field: "couponCode" }] }, 422);
      }
      if (init?.method === "POST" && u.endsWith("/bookings")) return json({ id: "b1" }, 201);
      if (u.includes("/teachers/t1/availability")) return json([slot]);
      if (u.includes("/teachers/t1/reviews")) return json({ items: [], page: 1, pageSize: 10, totalCount: 0 });
      if (u.includes("/teachers/t1/packages")) return json([]);
      if (u.endsWith("/teachers/t1")) return json(teacher);
      return json([]);
    });
  });
  afterEach(() => vi.unstubAllGlobals());

  const open = () => render(
    <MemoryRouter initialEntries={["/teachers/t1"]}>
      <Routes><Route path="/teachers/:id" element={<TeacherPage />} /></Routes>
    </MemoryRouter>);

  it("needs a chosen time, applies a valid code and sends it with the booking", async () => {
    open();
    const input = await screen.findByLabelText(/كوبون خصم/);
    await userEvent.type(input, "ten10");
    expect(screen.getByRole("button", { name: "تطبيق" })).toBeDisabled();           // لا وقت مختارًا بعد

    await userEvent.click(await screen.findByRole("radio"));
    await userEvent.click(screen.getByRole("button", { name: "تطبيق" }));
    expect(await screen.findByText(/تم تطبيق الكوبون/)).toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: "أرسل طلب الحجز" }));
    await waitFor(() => expect(fetchMock.mock.calls.some(c => String(c[0]).endsWith("/bookings") && c[1]?.method === "POST")).toBe(true));
    const call = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/bookings") && c[1]?.method === "POST")!;
    expect(JSON.parse(call[1].body).couponCode).toBe("TEN10");
  });

  it("shows the server message for an invalid code and books without a coupon", async () => {
    open();
    await userEvent.click(await screen.findByRole("radio"));
    await userEvent.type(screen.getByLabelText(/كوبون خصم/), "NOPE");
    await userEvent.click(screen.getByRole("button", { name: "تطبيق" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("الكوبون غير صالح أو منتهي.");

    await userEvent.click(screen.getByRole("button", { name: "أرسل طلب الحجز" }));
    await waitFor(() => expect(fetchMock.mock.calls.some(c => String(c[0]).endsWith("/bookings") && c[1]?.method === "POST")).toBe(true));
    const call = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/bookings") && c[1]?.method === "POST")!;
    expect(JSON.parse(call[1].body).couponCode).toBeNull();
  });
});

describe("Admin coupons", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  it("creates a percent coupon and toggles an existing one", async () => {
    const existing = {
      id: "c1", code: "WELCOME", description: null, kind: "Percent", value: 10, validFromUtc: "2030-01-01T00:00:00Z", validToUtc: null,
      maxRedemptions: 50, perUserLimit: 1, firstBookingOnly: true, isActive: true, used: 3, totalDiscount: 36
    };
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) =>
      init?.method === "POST" || init?.method === "PUT" ? json({}, 201)
        : String(url).includes("/admin/coupons") ? json([existing])
        : json({ items: [], page: 1, pageSize: 50, totalCount: 0 }));
    render(<AdminFinance />);
    await userEvent.click(screen.getByRole("tab", { name: "الكوبونات" }));
    expect(await screen.findByText("WELCOME")).toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: "إيقاف" }));
    const put = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/admin/coupons/c1") && c[1]?.method === "PUT")!;
    expect(JSON.parse(put[1].body)).toMatchObject({ code: "WELCOME", isActive: false, firstBookingOnly: true });

    await userEvent.type(screen.getByLabelText("الكود (إنجليزي)"), "SPRING15");
    await userEvent.clear(screen.getByLabelText("النسبة %"));
    await userEvent.type(screen.getByLabelText("النسبة %"), "15");
    await userEvent.click(screen.getByRole("button", { name: "إضافة الكوبون" }));
    const post = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/admin/coupons") && c[1]?.method === "POST")!;
    expect(JSON.parse(post[1].body)).toMatchObject({ code: "SPRING15", kind: "Percent", value: 15, perUserLimit: 1, isActive: true });
  });
});
