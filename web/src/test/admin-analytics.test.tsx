import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AdminAnalytics } from "../pages/AdminAnalytics";

const sample = {
  from: "2026-10-08", to: "2026-11-06", totalBookings: 40, completed: 30, cancelled: 4, cancellationRate: 0.1, activeTeachers: 7,
  grossAmount: 3000, commissionAmount: 450, averageBookingValue: 100,
  byStatus: [{ status: "Completed", count: 30 }, { status: "Cancelled", count: 4 }],
  daily: [{ date: "2026-11-06", bookings: 3, completed: 2 }],
  topDistricts: [{ districtId: 1, districtNameAr: "الفناتير", bookings: 9, completed: 6 }]
};

const funnel = {
  from: "2026-10-08", to: "2026-11-06", overallRate: 0.05,
  steps: [
    { key: "visit", label: "زيارات", count: 200, rateFromPrevious: null },
    { key: "search", label: "بحث", count: 100, rateFromPrevious: 0.5 },
    { key: "booking_confirmed", label: "حجز مؤكد", count: 10, rateFromPrevious: 0.1 }
  ]
};
const reply = (b: unknown) => new Response(JSON.stringify(b), { status: 200, headers: { "Content-Type": "application/json" } });

describe("Admin analytics", () => {
  const fetchMock = vi.fn();
  beforeEach(() => {
    vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset();
    fetchMock.mockImplementation(async (u: unknown) => reply(String(u).includes("/funnel") ? funnel : sample));
  });
  afterEach(() => vi.unstubAllGlobals());

  it("shows the period figures and reloads when the period changes", async () => {
    render(<AdminAnalytics />);
    expect(await screen.findByText("10.0%")).toBeInTheDocument();
    expect(screen.getByText("الفناتير:", { exact: false })).toBeInTheDocument();
    expect(fetchMock.mock.calls.map(c => String(c[0])).some(u => u.includes("/admin/dashboard/analytics?from="))).toBe(true);
    expect(await screen.findByText("5.0%")).toBeInTheDocument();
    expect(screen.getByText("(50.0% من الخطوة السابقة)")).toBeInTheDocument();

    await userEvent.click(screen.getByRole("tab", { name: "آخر 7 أيام" }));
    await vi.waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(4));
  });
});
