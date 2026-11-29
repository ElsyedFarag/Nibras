import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { NoShowButton, canReportNoShow } from "../pages/NoShow";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

describe("No-show", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  it("asks for confirmation, then reports", async () => {
    fetchMock.mockResolvedValue(json(200, { bookingId: "b1", absentParty: "Teacher", refundAmount: 100, currency: "SAR" }));
    const done = vi.fn();
    render(<NoShowButton bookingId="b1" reporter="student" onDone={done} />);
    await userEvent.click(screen.getByRole("button", { name: "المدرس لم يحضر" }));
    expect(fetchMock).not.toHaveBeenCalled();
    await userEvent.click(screen.getByRole("button", { name: "أؤكد عدم الحضور" }));
    expect(String(fetchMock.mock.calls[0][0])).toContain("/bookings/b1/no-show");
    expect(done).toHaveBeenCalled();
  });

  it("can be cancelled without calling the server", async () => {
    render(<NoShowButton bookingId="b1" reporter="teacher" onDone={() => {}} />);
    await userEvent.click(screen.getByRole("button", { name: "الطالب لم يحضر" }));
    await userEvent.click(screen.getByRole("button", { name: "تراجع" }));
    expect(fetchMock).not.toHaveBeenCalled();
    expect(screen.getByRole("button", { name: "الطالب لم يحضر" })).toBeInTheDocument();
  });

  it("is offered only after the 15-minute wait and before the report deadline", () => {
    const now = Date.parse("2030-01-01T10:00:00Z");
    const b = (startMin: number, endMin: number, status: "Confirmed" | "InProgress" = "Confirmed") => ({
      status, startUtc: new Date(now + startMin * 60_000).toISOString(), endUtc: new Date(now + endMin * 60_000).toISOString()
    });
    expect(canReportNoShow(b(-10, 50), now)).toBe(false);
    expect(canReportNoShow(b(-20, 40), now)).toBe(true);
    expect(canReportNoShow(b(-20, 40, "InProgress"), now)).toBe(false);
    expect(canReportNoShow(b(-3000, -2900), now)).toBe(false);
  });

  it("online: asks to join the room first while the link is open, then offers the report", () => {
    const soon = new Date(Date.now() + 3600_000).toISOString();
    const { unmount } = render(<NoShowButton bookingId="b1" reporter="student" onDone={() => {}} mode="Online" joined={false} endUtc={soon} />);
    expect(screen.getByText(/ادخل غرفة الحصة أولًا/)).toBeInTheDocument();
    expect(screen.queryByRole("button")).not.toBeInTheDocument();
    unmount();
    render(<NoShowButton bookingId="b1" reporter="student" onDone={() => {}} mode="Online" joined endUtc={soon} />);
    expect(screen.getByRole("button", { name: "المدرس لم يحضر" })).toBeInTheDocument();
  });

  it("online without a join record after the link closed is sent to support", async () => {
    fetchMock.mockResolvedValue(json(200, { bookingId: "b1", absentParty: "Teacher", refundAmount: 0, currency: "SAR", escalated: true, ticketReference: "NB-ABC123" }));
    const gone = new Date(Date.now() - 5 * 3600_000).toISOString();
    render(<NoShowButton bookingId="b1" reporter="student" onDone={() => {}} mode="Online" joined={false} endUtc={gone} />);
    await userEvent.click(screen.getByRole("button", { name: "المدرس لم يحضر" }));
    expect(screen.getByText(/سيُرسل البلاغ إلى الدعم/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "أرسل البلاغ إلى الدعم" }));
    expect(fetchMock).toHaveBeenCalled();
  });
});
