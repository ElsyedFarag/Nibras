import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { FeedbackProvider } from "../feedback";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { CalendarButton } from "../pages/CalendarButton";

describe("Calendar button", () => {
  const fetchMock = vi.fn();
  beforeEach(() => {
    vi.stubGlobal("fetch", fetchMock);
    fetchMock.mockReset();
    URL.createObjectURL = vi.fn(() => "blob:x");
    URL.revokeObjectURL = vi.fn();
  });
  afterEach(() => vi.unstubAllGlobals());

  it("downloads the .ics file of the booking", async () => {
    fetchMock.mockResolvedValue(new Response("BEGIN:VCALENDAR", { status: 200, headers: { "Content-Type": "text/calendar" } }));
    render(<FeedbackProvider><CalendarButton bookingId="b1" /></FeedbackProvider>);
    await userEvent.click(screen.getByRole("button", { name: "إضافة للتقويم" }));
    await vi.waitFor(() => expect(fetchMock).toHaveBeenCalled());
    expect(String(fetchMock.mock.calls[0][0])).toBe("/api/v1/bookings/b1/calendar.ics");
  });

  it("shows the server error when the lesson is not confirmed", async () => {
    fetchMock.mockResolvedValue(new Response(JSON.stringify({ title: "x", detail: "يتوفر ملف التقويم للحصص المؤكدة فقط." }), { status: 400, headers: { "Content-Type": "application/problem+json" } }));
    render(<FeedbackProvider><CalendarButton bookingId="b2" /></FeedbackProvider>);
    await userEvent.click(screen.getByRole("button", { name: "إضافة للتقويم" }));
    expect(await screen.findByRole("alert")).toBeInTheDocument();
  });
});
