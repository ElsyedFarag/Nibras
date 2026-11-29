import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { FeedbackProvider } from "../feedback";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { MeetingButton, canJoinMeeting } from "../pages/Meeting";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

describe("Online meeting", () => {
  const fetchMock = vi.fn();
  const openMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); vi.stubGlobal("open", openMock); fetchMock.mockReset(); openMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  it("opens the link returned by the server", async () => {
    fetchMock.mockResolvedValue(json(200, { url: "https://meet.example.sa/nibras-abc", opensAtUtc: "", expiresAtUtc: "", joinedAs: "Student" }));
    render(<FeedbackProvider><MeetingButton bookingId="b1" /></FeedbackProvider>);
    await userEvent.click(screen.getByRole("button", { name: "دخول الحصة الأونلاين" }));
    expect(await screen.findByText("رابط الحصة")).toBeInTheDocument();
    expect(String(fetchMock.mock.calls[0][0])).toContain("/bookings/b1/meeting/join");
    expect(openMock).toHaveBeenCalledWith("https://meet.example.sa/nibras-abc", "_blank", "noopener,noreferrer");
  });

  it("shows the server message when the window is not open yet", async () => {
    fetchMock.mockResolvedValue(json(409, { statusCode: 409, message: "يظهر الرابط قبل موعد الحصة بـ 15 دقيقة.", errors: [{ code: "INVALID_STATE_TRANSITION", message: "يظهر الرابط قبل موعد الحصة بـ 15 دقيقة." }] }));
    render(<FeedbackProvider><MeetingButton bookingId="b1" /></FeedbackProvider>);
    await userEvent.click(screen.getByRole("button", { name: "دخول الحصة الأونلاين" }));
    expect(await screen.findByText(/15 دقيقة/)).toBeInTheDocument();
    expect(openMock).not.toHaveBeenCalled();
  });

  it("is offered only for confirmed-or-later online lessons", () => {
    expect(canJoinMeeting("Online", "Confirmed")).toBe(true);
    expect(canJoinMeeting("Online", "PendingPayment")).toBe(false);
    expect(canJoinMeeting("Home", "Confirmed")).toBe(false);
  });
});
