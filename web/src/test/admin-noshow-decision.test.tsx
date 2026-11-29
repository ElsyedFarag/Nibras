import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { NoShowDecisionPanel } from "../pages/AdminSupport";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const evidence = (over: object = {}) => ({
  ticketId: "t1", bookingId: "b1", reporter: "Student", mode: "Online", bookingStatus: "Confirmed",
  startUtc: "2030-01-01T10:00:00Z", endUtc: "2030-01-01T11:00:00Z", teacherName: "أحمد", studentName: "سارة",
  teacherJoinedAtUtc: null, studentJoinedAtUtc: null, total: 100, currency: "SAR", canDecide: true, ...over
});

describe("No-show decision panel", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  it("shows the join evidence and applies a decision only with a choice and a reason", async () => {
    fetchMock.mockImplementation(async (_u: string, init?: RequestInit) => init?.method === "POST" ? json(200, {}) : json(200, evidence()));
    const done = vi.fn();
    render(<NoShowDecisionPanel ticketId="t1" onDone={done} />);
    expect(await screen.findByText(/المدرس أحمد: لم يدخل/)).toBeInTheDocument();
    expect(screen.getByText(/الطالب سارة: لم يدخل/)).toBeInTheDocument();

    const apply = screen.getByRole("button", { name: "تطبيق القرار" });
    expect(apply).toBeDisabled();
    await userEvent.click(screen.getByRole("radio", { name: /المدرس لم يحضر/ }));
    expect(apply).toBeDisabled(); // السبب ناقص
    await userEvent.type(screen.getByLabelText(/مبرر القرار/), "لا دخول للمدرس");
    await userEvent.click(apply);

    const call = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/admin/support/tickets/t1/no-show-decision"));
    expect(JSON.parse(call![1].body)).toEqual({ decision: "TeacherAbsent", note: "لا دخول للمدرس" });
    expect(done).toHaveBeenCalled();
  });

  it("offers only dismissal when the booking is no longer confirmed, and nothing once decided", async () => {
    fetchMock.mockImplementation(async () => json(200, evidence({ bookingStatus: "Cancelled" })));
    const { unmount } = render(<NoShowDecisionPanel ticketId="t1" onDone={() => {}} />);
    expect(await screen.findByRole("radio", { name: /رفض البلاغ/ })).toBeInTheDocument();
    expect(screen.queryByRole("radio", { name: /المدرس لم يحضر/ })).not.toBeInTheDocument();
    unmount();

    fetchMock.mockImplementation(async () => json(200, evidence({ canDecide: false })));
    render(<NoShowDecisionPanel ticketId="t1" onDone={() => {}} />);
    await vi.waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(2));
    expect(screen.queryByRole("button", { name: "تطبيق القرار" })).not.toBeInTheDocument();
  });
});
