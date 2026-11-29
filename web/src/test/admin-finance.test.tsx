import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AdminFinance } from "../pages/AdminFinance";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

describe("Admin finance", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  it("approves a pending refund", async () => {
    const refund = { id: "r1", paymentId: "p1", bookingId: "b1", amount: 50, currency: "SAR", kind: "Dispute", status: "PendingApproval", reason: "dispute:x", requestedBy: null, approvedBy: null, providerReference: null, createdAtUtc: "2030-01-01T10:00:00Z", completedAtUtc: null };
    fetchMock.mockImplementation(async (_u: string, init?: RequestInit) =>
      init?.method === "POST" ? json(200, {}) : json(200, { items: [refund], page: 1, pageSize: 50, totalCount: 1 }));
    render(<AdminFinance />);
    await userEvent.click(await screen.findByRole("button", { name: "اعتماد" }));
    expect(fetchMock.mock.calls.some(c => String(c[0]).endsWith("/admin/refunds/r1/approve") && c[1]?.method === "POST")).toBe(true);
  });

  it("requires a transfer reference before marking a payout paid", async () => {
    const payout = { id: "o1", teacherId: "t1", amount: 90, currency: "SAR", status: "Processing", providerReference: null, failureReason: null, itemCount: 1, requestedAtUtc: "2030-01-01T10:00:00Z", paidAtUtc: null };
    // الإجابة بحسب المسار: تبويب الاستردادات (الافتراضي) يطلب /admin/refunds وليس /admin/payouts
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) =>
      init?.method === "POST" ? json(200, {})
        : url.includes("/admin/payouts") ? json(200, { items: [payout], page: 1, pageSize: 50, totalCount: 1 })
        : json(200, { items: [], page: 1, pageSize: 50, totalCount: 0 }));
    render(<AdminFinance />);
    await userEvent.click(screen.getByRole("tab", { name: "مستحقات المدرسين" }));
    const paid = await screen.findByRole("button", { name: "تأكيد الدفع" });
    expect(paid).toBeDisabled();
    await userEvent.type(screen.getByLabelText("مرجع التحويل"), "TRX-1");
    await userEvent.click(paid);
    const call = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/admin/payouts/o1/transition"));
    expect(JSON.parse(call![1].body)).toMatchObject({ action: "Paid", providerReference: "TRX-1" });
  });

  it("creates a commission rule from a percentage", async () => {
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) =>
      init?.method === "POST" ? json(201, {})
        : url.includes("/admin/commission-rules") ? json(200, [])
        : json(200, { items: [], page: 1, pageSize: 50, totalCount: 0 }));
    render(<AdminFinance />);
    await userEvent.click(screen.getByRole("tab", { name: "العمولات" }));
    await userEvent.click(await screen.findByRole("button", { name: "إضافة" }));
    const call = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/admin/commission-rules") && c[1]?.method === "POST");
    expect(JSON.parse(call![1].body)).toMatchObject({ rate: 0.15, appliesTo: null, isActive: true });
  });

  it("shows the transfer details of a pending payout on request", async () => {
    const payout = { id: "o2", teacherId: "t1", amount: 102, currency: "SAR", status: "Pending", providerReference: null, failureReason: null, itemCount: 1, requestedAtUtc: "2030-01-01T10:00:00Z", paidAtUtc: null };
    fetchMock.mockImplementation(async (url: string) =>
      url.includes("/admin/payouts/o2/bank-details") ? json(200, { payoutId: "o2", teacherId: "t1", holderName: "فرج السيد", iban: "SA0380000000608010167519", amount: 102, currency: "SAR" })
        : url.includes("/admin/payouts") ? json(200, { items: [payout], page: 1, pageSize: 50, totalCount: 1 })
        : json(200, { items: [], page: 1, pageSize: 50, totalCount: 0 }));
    render(<AdminFinance />);
    await userEvent.click(screen.getByRole("tab", { name: "مستحقات المدرسين" }));
    await userEvent.click(await screen.findByRole("button", { name: "بيانات التحويل" }));
    expect(await screen.findByText("SA0380000000608010167519")).toBeInTheDocument();
    expect(screen.getByText(/فرج السيد/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "تصدير المعلّقة CSV للبنك" })).toBeInTheDocument();
  });
});
