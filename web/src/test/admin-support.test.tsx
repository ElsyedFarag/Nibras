import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AuthProvider } from "../auth";
import { AdminSupport } from "../pages/AdminSupport";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const item = { id: "d1", bookingId: "b1", reason: "TeacherNoShow", status: "Open", decision: null, openedByRole: "Student", createdAtUtc: "2030-01-01T10:00:00Z" };
const detail = {
  dispute: { ...item, details: "لم يحضر المدرس", decisionNote: null, refundAmount: null, decidedAtUtc: null },
  bookingStatus: "Disputed", mode: "Online", startUtc: "2030-01-01T10:00:00Z", endUtc: "2030-01-01T11:00:00Z",
  lessonPrice: 100, travelFee: 0, lessonStartedAtUtc: null, lessonEndedAtUtc: null, completionSource: null, history: [], payment: null
};

const supportUser = { accessToken: "t", expiresAtUtc: "2030-01-01T00:00:00Z", consentRequired: false, user: { id: "s1", displayName: "دعم", roles: ["Support"] } };

describe("Admin support", () => {
  const fetchMock = vi.fn();
  // الصفحة تقرأ المستخدم لتحديد التبويبات: نضيف رد الجلسة فوق ما يضبطه كل اختبار ثم نعرض داخل AuthProvider
  const renderSupport = (user: unknown = supportUser) => {
    const inner = fetchMock.getMockImplementation()!;
    fetchMock.mockImplementation(async (u: string, i?: unknown) => String(u).endsWith("/auth/refresh") ? json(200, user) : inner(u, i));
    render(<AuthProvider><AdminSupport /></AuthProvider>);
  };
  beforeEach(async () => {
    vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset();
    await new Promise(r => setTimeout(r, 10)); // يتيح لطلب تجديد الجلسة المشترك (setTimeout 0 في api.ts) أن يُصفَّر بين الاختبارات
  });
  afterEach(() => vi.unstubAllGlobals());

  it("decides a dispute with a note", async () => {
    fetchMock.mockImplementation(async (url: string) => {
      if (url.includes("/admin/disputes/d1/decision")) return json(200, detail.dispute);
      if (url.includes("/admin/disputes/d1")) return json(200, detail);
      return json(200, { items: [item], page: 1, pageSize: 50, totalCount: 1 });
    });
    renderSupport();
    await userEvent.click(await screen.findByRole("button", { name: "فتح" }));
    const submit = await screen.findByRole("button", { name: "تسجيل القرار" });
    expect(submit).toBeDisabled(); // التعليل مطلوب
    await userEvent.type(screen.getByLabelText(/تعليل القرار/), "المدرس لم يحضر");
    await userEvent.click(submit);
    const call = fetchMock.mock.calls.find(c => String(c[0]).includes("/decision"));
    expect(call).toBeTruthy();
    expect(JSON.parse(call![1].body)).toMatchObject({ decision: "Rejected", note: "المدرس لم يحضر", amount: null });
  });

  it("lists tickets in the tickets tab", async () => {
    fetchMock.mockImplementation(async (url: string) => {
      if (url.includes("/admin/support/tickets"))
        return json(200, { items: [{ id: "t1", reference: "T-1", category: "Payment", priority: "High", status: "Open", subject: "مشكلة دفع", assignedTo: null, bookingId: null, createdAtUtc: "2030-01-01T10:00:00Z", updatedAtUtc: "2030-01-01T10:00:00Z", firstResponseAtUtc: null }], page: 1, pageSize: 50, totalCount: 1 });
      return json(200, { items: [], page: 1, pageSize: 50, totalCount: 0 });
    });
    renderSupport();
    await userEvent.click(await screen.findByRole("tab", { name: "التذاكر" }));
    expect(await screen.findByText(/مشكلة دفع/)).toBeInTheDocument();
  });

  it("hides a reported review only with a note", async () => {
    fetchMock.mockImplementation(async (url: string) => {
      if (url.includes("/resolve")) return json(200, {});
      if (url.includes("/admin/review-reports"))
        return json(200, { items: [{ id: "r1", reviewId: "v1", rating: 1, comment: "سيئ", reviewStatus: "Visible", reason: "إساءة", status: "Open", createdAtUtc: "2030-01-01T10:00:00Z" }], page: 1, pageSize: 50, totalCount: 1 });
      return json(200, { items: [], page: 1, pageSize: 50, totalCount: 0 });
    });
    renderSupport();
    await userEvent.click(await screen.findByRole("tab", { name: "بلاغات التقييمات" }));
    const hide = await screen.findByRole("button", { name: "إخفاء التقييم" });
    expect(hide).toBeDisabled();
    await userEvent.type(screen.getByLabelText(/تعليل القرار/), "إساءة واضحة");
    await userEvent.click(hide);
    const call = fetchMock.mock.calls.find(c => String(c[0]).includes("/review-reports/r1/resolve"));
    expect(JSON.parse(call![1].body)).toEqual({ decision: "Upheld", note: "إساءة واضحة" });
  });

  it("opens a reported conversation and resolves it", async () => {
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (init?.method === "POST") return json(200, {});
      if (url.endsWith("/admin/message-reports/m1")) return json(200, { reportId: "m1", bookingId: "b1", status: "Open", reason: "إساءة", reportedMessageId: "x", messages: [{ id: "x", senderRole: "Student", body: "نص مبلَّغ", createdAtUtc: "2030-01-01T10:00:00Z", isReported: true }] });
      if (url.includes("/admin/message-reports")) return json(200, { items: [{ id: "m1", bookingId: "b1", messageId: "x", reason: "إساءة", status: "Open", createdAtUtc: "2030-01-01T10:00:00Z" }], page: 1, pageSize: 50, totalCount: 1 });
      return json(200, { items: [], page: 1, pageSize: 50, totalCount: 0 });
    });
    renderSupport();
    await userEvent.click(await screen.findByRole("tab", { name: "بلاغات الرسائل" }));
    await userEvent.click(await screen.findByRole("button", { name: "فتح المحادثة" }));
    expect(await screen.findByText("نص مبلَّغ")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "تمت المراجعة" }));
    const call = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/admin/message-reports/m1/resolve"));
    expect(JSON.parse(call![1].body)).toEqual({ decision: "Reviewed", note: null });
  });

  it("shows an admin without the support role only the disputes page, starting on pending appeals", async () => {
    fetchMock.mockImplementation(async (url: string) => {
      if (url.includes("appealPending=true")) return json(200, { items: [{ ...item, status: "Resolved", decision: "Rejected", appealStatus: "Pending", appealedAtUtc: "2030-01-02T10:00:00Z" }], page: 1, pageSize: 50, totalCount: 1 });
      return json(200, { items: [], page: 1, pageSize: 50, totalCount: 0 });
    });
    renderSupport({ ...supportUser, user: { id: "a1", displayName: "مدير", roles: ["Admin"] } });
    expect(await screen.findByText(/استئناف بانتظار المراجعة •/)).toBeInTheDocument();
    expect(screen.queryByRole("tab", { name: "التذاكر" })).not.toBeInTheDocument();
  });

  it("accepts an appeal with a partial refund amount so a refund request is created", async () => {
    const resolved = {
      ...detail, bookingStatus: "Completed",
      dispute: { ...detail.dispute, status: "Resolved", decision: "Rejected", decisionNote: "رُفض", appealStatus: "Pending", appealReason: "أطلب إعادة النظر في القرار" },
      payment: { status: "Succeeded", amount: 120, refundedAmount: 0, refundReserved: 0, currency: "SAR" }
    };
    fetchMock.mockImplementation(async (url: string) => {
      if (url.includes("/appeal/review")) return json(200, resolved.dispute);
      if (url.includes("/admin/disputes/d1")) return json(200, resolved);
      return json(200, { items: [{ ...item, status: "Resolved" }], page: 1, pageSize: 50, totalCount: 1 });
    });
    renderSupport({ ...supportUser, user: { id: "s1", displayName: "مدير", roles: ["Support", "Admin"] } });
    await userEvent.click(await screen.findByRole("button", { name: "فتح" }));
    await userEvent.type(await screen.findByLabelText(/تعليل قرار الاستئناف/), "قصور جزئي");
    const accept = screen.getByRole("button", { name: "قبول الاستئناف" });
    expect(accept).toBeDisabled(); // الاسترداد الجزئي يحتاج مبلغًا
    await userEvent.type(screen.getByLabelText(/مبلغ الاسترداد/), "35");
    await userEvent.click(accept);
    const call = fetchMock.mock.calls.find(c => String(c[0]).includes("/appeal/review"));
    expect(JSON.parse(call![1].body)).toEqual({ outcome: "Overturned", note: "قصور جزئي", decision: "PartialRefund", amount: 35 });
  });
});
