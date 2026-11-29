import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { RescheduleSection } from "../pages/Reschedule";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

describe("Reschedule", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  it("proposes a new slot", async () => {
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (init?.method === "POST") return json(201, {});
      if (url.includes("/reschedule-requests")) return json(200, []);
      return json(200, [{ slotId: "s1", startUtc: "2030-01-02T10:00:00Z", endUtc: "2030-01-02T11:00:00Z", startLocal: "", endLocal: "", durationMinutes: 60, mode: "Online" }]);
    });
    render(<RescheduleSection bookingId="b1" teacherId="t1" mode="Online" onChanged={() => {}} />);
    await userEvent.click(screen.getByRole("button", { name: "إعادة الجدولة" }));
    const send = await screen.findByRole("button", { name: "إرسال الطلب" });
    expect(send).toBeDisabled();
    await userEvent.selectOptions(await screen.findByLabelText("الموعد المقترح"), "s1");
    await userEvent.click(send);
    const call = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/bookings/b1/reschedule-requests") && c[1]?.method === "POST");
    expect(JSON.parse(call![1].body)).toEqual({ proposedSlotId: "s1", reason: null });
  });

  it("lets the other party approve a pending request", async () => {
    const req = { id: "r1", bookingId: "b1", status: "Pending", requestedByRole: "Student", requestedByMe: false, canRespond: true,
      originalStartUtc: "2030-01-01T10:00:00Z", proposedStartUtc: "2030-01-02T10:00:00Z", proposedEndUtc: "2030-01-02T11:00:00Z",
      reason: null, responseReason: null, expiresAtUtc: "2030-01-01T00:00:00Z", createdAtUtc: "2029-12-31T10:00:00Z", respondedAtUtc: null };
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) =>
      init?.method === "POST" ? json(200, {}) : url.includes("/reschedule-requests") ? json(200, [req]) : json(200, []));
    render(<RescheduleSection bookingId="b1" teacherId="t1" mode="Online" onChanged={() => {}} />);
    await userEvent.click(screen.getByRole("button", { name: "إعادة الجدولة" }));
    await userEvent.click(await screen.findByRole("button", { name: "موافقة" }));
    expect(fetchMock.mock.calls.some(c => String(c[0]).endsWith("/reschedule-requests/r1/approve"))).toBe(true);
  });

  it("asks for slots in the booked district for a home lesson", async () => {
    fetchMock.mockImplementation(async (url: string) => {
      if (url.endsWith("/bookings/b1")) return json(200, { location: { districtId: 7, districtNameAr: "حي" } });
      if (url.includes("/reschedule-requests")) return json(200, []);
      return json(200, []);
    });
    render(<RescheduleSection bookingId="b1" teacherId="t1" mode="Home" onChanged={() => {}} />);
    await userEvent.click(screen.getByRole("button", { name: "إعادة الجدولة" }));
    await screen.findByText("لا فترات متاحة حاليًا عند هذا المدرس.");
    expect(fetchMock.mock.calls.some(c => String(c[0]).includes("/teachers/t1/availability?mode=Home&districtId=7"))).toBe(true);
  });
});
