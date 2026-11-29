import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { DisputeView } from "../pages/DisputeNotice";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const dispute = {
  id: "d1", bookingId: "b1", reason: "QualityIssue", details: "x", status: "Resolved", openedByRole: "Student",
  createdAtUtc: "2026-11-01T00:00:00Z", decision: "Rejected", decisionNote: "لا يوجد ما يثبت", refundAmount: null, decidedAtUtc: "2026-11-02T00:00:00Z",
  canAppeal: true
};

describe("Dispute appeal", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  it("lets a party appeal once with a reason", async () => {
    fetchMock.mockImplementation(async (_url: string, init?: RequestInit) =>
      init?.method === "POST" ? json(200, { ...dispute, canAppeal: false, appealStatus: "Pending" }) : json(200, dispute));
    render(<DisputeView bookingId="b1" />);
    await userEvent.click(await screen.findByRole("button", { name: "استأنف القرار" }));
    await userEvent.type(screen.getByLabelText("سبب الاستئناف"), "القرار لم يراعِ ما حدث فعلًا");
    await userEvent.click(screen.getByRole("button", { name: "إرسال الاستئناف" }));
    const call = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/bookings/b1/disputes/appeal") && c[1]?.method === "POST");
    expect(JSON.parse(call![1].body)).toEqual({ reason: "القرار لم يراعِ ما حدث فعلًا" });
  });

  it("shows nothing when the booking has no dispute", async () => {
    fetchMock.mockResolvedValue(json(404, { errors: [{ code: "NOT_FOUND", message: "غير موجود" }] }));
    const { container } = render(<DisputeView bookingId="b2" />);
    await vi.waitFor(() => expect(fetchMock).toHaveBeenCalled());
    expect(container).toBeEmptyDOMElement();
  });
});
