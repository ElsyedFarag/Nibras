import { render, screen } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ReceiptPage } from "../pages/Receipt";

const json = (status: number, body: unknown) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
const receipt = {
  receiptNumber: "NR-20261108-AB12CD34", issuedAtUtc: "2026-11-08T10:00:00Z", bookingId: "b1", payerName: "سارة محمد", teacherName: "فرج السيد",
  subjectNameAr: "الرياضيات", mode: "Online", lessonStartUtc: "2026-11-10T16:00:00Z", lessonEndUtc: "2026-11-10T17:00:00Z",
  amount: 120, refundedAmount: 30, netAmount: 90, currency: "SAR", paymentStatus: "PartiallyRefunded", notice: "هذا إيصال دفع وليس فاتورة ضريبية."
};

describe("Receipt page", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());
  const open = () => render(<MemoryRouter initialEntries={["/bookings/b1/receipt"]}><Routes><Route path="/bookings/:id/receipt" element={<ReceiptPage />} /></Routes></MemoryRouter>);

  it("shows the receipt, the refund, the net amount and the not-a-tax-invoice notice", async () => {
    fetchMock.mockResolvedValue(json(200, receipt));
    open();
    expect(await screen.findByText("NR-20261108-AB12CD34")).toBeInTheDocument();
    expect(screen.getByText("سارة محمد")).toBeInTheDocument();
    expect(screen.getByText("فرج السيد")).toBeInTheDocument();
    expect(screen.getByText("المبلغ المُسترد")).toBeInTheDocument();
    expect(screen.getByText("الصافي")).toBeInTheDocument();
    expect(screen.getByText("هذا إيصال دفع وليس فاتورة ضريبية.")).toBeInTheDocument();
    expect(fetchMock.mock.calls[0][0]).toContain("/bookings/b1/receipt");
  });

  it("shows the server message when the booking is not paid", async () => {
    fetchMock.mockResolvedValue(json(400, { message: "لا يوجد إيصال: لم يتم دفع هذا الحجز بعد.", errors: [{ code: "VALIDATION", message: "لا يوجد إيصال: لم يتم دفع هذا الحجز بعد." }] }));
    open();
    expect((await screen.findAllByText(/لا يوجد إيصال/)).length).toBeGreaterThan(0);
  });
});
