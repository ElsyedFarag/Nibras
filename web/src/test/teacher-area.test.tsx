import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { TeacherArea } from "../pages/TeacherArea";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const booking = {
  id: "b1", status: "PendingTeacherApproval", viewerRole: "Teacher", teacherId: "t", teacherDisplayName: "م",
  studentDisplayName: "سارة", subjectNameAr: "الرياضيات", stageNameAr: "ثانوي", mode: "Online",
  startUtc: "2030-01-01T10:00:00Z", endUtc: "2030-01-01T11:00:00Z", startLocal: "", endLocal: "",
  price: 100, travelFee: 0, total: 100, currency: "SAR", expiresAtUtc: null, statusReason: null,
  startCode: null, refundAmount: null, createdAtUtc: "2029-12-31T10:00:00Z"
};

describe("Teacher bookings", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  it("accepts a pending request through the API", async () => {
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url.includes("/bookings/b1/accept")) return json(200, { ...booking, status: "PendingPayment" });
      if (init?.method === "POST") return json(404, { message: "x", errors: [] });
      return json(200, { items: [booking], page: 1, pageSize: 50, totalCount: 1 });
    });

    render(<TeacherArea />);
    await userEvent.click(await screen.findByRole("button", { name: "قبول" }));

    const accept = fetchMock.mock.calls.find(c => String(c[0]).includes("/bookings/b1/accept"));
    expect(accept).toBeTruthy();
    expect(accept![1].method).toBe("POST");
  });

  it("shows an empty state with guidance", async () => {
    // كل طلب يحتاج Response جديدًا (جسم الرد يُقرأ مرة واحدة)، وبطاقة الجودة تطلب /teacher/quality أيضًا
    fetchMock.mockImplementation(async () => json(200, { items: [], page: 1, pageSize: 50, totalCount: 0 }));
    render(<TeacherArea />);
    expect(await screen.findByText(/لا توجد طلبات حجز بعد/)).toBeInTheDocument();
  });
});

describe("New teacher without a profile", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  it("shows the creation form on 404 and saves it with PUT", async () => {
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url.endsWith("/teacher/profile") && init?.method === "PUT") return json(200, {});
      if (url.endsWith("/teacher/profile")) return json(404, { statusCode: 404, message: "غير موجود", errors: [] });
      return json(200, { items: [], page: 1, pageSize: 50, totalCount: 0 });
    });

    render(<TeacherArea />);
    await userEvent.click(screen.getByRole("tab", { name: "الملف" }));
    expect(await screen.findByText(/لم تنشئ ملفك بعد/)).toBeInTheDocument();
    expect(screen.queryByRole("alert")).toBeNull();

    await userEvent.type(screen.getByLabelText("الاسم المعروض"), "أ. سارة");
    await userEvent.type(screen.getByLabelText(/الاسم القانوني/), "سارة محمد");
    await userEvent.type(screen.getByLabelText("نبذة"), "مدرسة رياضيات");
    await userEvent.type(screen.getByLabelText("المؤهل"), "بكالوريوس");
    await userEvent.click(screen.getByRole("button", { name: "حفظ الملف" }));

    const put = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/teacher/profile") && c[1]?.method === "PUT");
    expect(put).toBeTruthy();
    expect(JSON.parse(put![1].body)).toMatchObject({ displayName: "أ. سارة", languages: ["ar"], lessonModes: "Online" });
  });
});

describe("Validation errors", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  it("lists each rejected field with its reason", async () => {
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url.endsWith("/teacher/profile") && init?.method === "PUT")
        return json(400, { statusCode: 400, message: "مدخلات غير صالحة.", errors: [{ code: "VALIDATION_FAILED", message: "الاسم قصير جدًا", field: "legalName" }] });
      if (url.endsWith("/teacher/profile")) return json(404, { statusCode: 404, message: "x", errors: [] });
      return json(200, { items: [], page: 1, pageSize: 50, totalCount: 0 });
    });

    render(<TeacherArea />);
    await userEvent.click(screen.getByRole("tab", { name: "الملف" }));
    await userEvent.type(await screen.findByLabelText("الاسم المعروض"), "أ. سارة");
    await userEvent.type(screen.getByLabelText(/الاسم القانوني/), "سا");
    await userEvent.type(screen.getByLabelText("نبذة"), "نبذة");
    await userEvent.type(screen.getByLabelText("المؤهل"), "بكالوريوس");
    await userEvent.click(screen.getByRole("button", { name: "حفظ الملف" }));

    const alert = await screen.findByRole("alert");
    expect(alert).toHaveTextContent("الاسم القانوني: الاسم قصير جدًا");
  });
});

describe("Teacher reviews", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  it("sends a single reply to a review", async () => {
    const review = { id: "v1", rating: 5, comment: "ممتاز", authorDisplayName: "سارة", createdAtUtc: "2030-01-01T10:00:00Z", teacherReply: null, teacherReplyAtUtc: null };
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (init?.method === "POST") return json(200, {});
      if (url.includes("/teacher/bookings")) return json(200, { items: [], page: 1, pageSize: 50, totalCount: 0 });
      if (url.includes("/teacher/profile")) return json(200, { userId: "t1", displayName: "م", offers: [], submitBlockers: [] });
      return json(200, { items: [review], page: 1, pageSize: 50, totalCount: 1 });
    });
    render(<TeacherArea />);
    await userEvent.click(screen.getByRole("tab", { name: "التقييمات" }));
    await userEvent.click(await screen.findByRole("button", { name: "رد" }));
    await userEvent.type(screen.getByLabelText(/ردك/), "شكرًا لك");
    await userEvent.click(screen.getByRole("button", { name: "إرسال الرد" }));
    const call = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/reviews/v1/reply"));
    expect(call).toBeTruthy();
    expect(JSON.parse(call![1].body)).toEqual({ text: "شكرًا لك" });
  });
});

describe("Teacher earnings filters", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  it("requests the earnings list with the chosen state", async () => {
    const earnings = { currency: "SAR", holding: 0, available: 102, inPayout: 0, paid: 0, items: [] };
    fetchMock.mockImplementation(async (url: string) =>
      String(url).includes("/teacher/earnings") ? json(200, earnings) : json(200, { items: [], page: 1, pageSize: 50, totalCount: 0 }));

    render(<TeacherArea />);
    await userEvent.click(await screen.findByRole("tab", { name: "الأرباح" }));
    await userEvent.selectOptions(await screen.findByLabelText("الحالة"), "available");

    await vi.waitFor(() =>
      expect(fetchMock.mock.calls.some(c => String(c[0]).includes("/teacher/earnings?state=available"))).toBe(true));
    expect(screen.getByRole("button", { name: "تصدير CSV" })).toBeInTheDocument();
  });
});

describe("Teacher wallet", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  const base = { currency: "SAR", available: 102, holding: 0, inPayout: 0, paid: 0, minPayoutAmount: 0, holdHours: 48, payouts: [] };
  const empty = { items: [], page: 1, pageSize: 50, totalCount: 0 };

  it("saves the bank account first and keeps withdrawal disabled until it exists", async () => {
    fetchMock.mockImplementation(async (url: string) => {
      if (String(url).includes("/teacher/wallet/bank-account")) return json(200, { holderName: "فرج", ibanMasked: "SA•• 7519" });
      if (String(url).includes("/teacher/wallet")) return json(200, { ...base, bankAccount: null, canWithdraw: false });
      return json(200, empty);
    });
    render(<TeacherArea />);
    await userEvent.click(await screen.findByRole("tab", { name: "المحفظة" }));
    expect(await screen.findByRole("button", { name: "سحب الرصيد المتاح" })).toBeDisabled();

    await userEvent.type(screen.getByLabelText(/اسم صاحب الحساب/), "فرج السيد");
    await userEvent.type(screen.getByLabelText(/الآيبان/), "SA0380000000608010167519");
    await userEvent.click(screen.getByRole("button", { name: "حفظ الحساب" }));

    await vi.waitFor(() => {
      const call = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/teacher/wallet/bank-account"));
      expect(call).toBeTruthy();
      expect(JSON.parse(call![1].body)).toEqual({ holderName: "فرج السيد", iban: "SA0380000000608010167519" });
    });
  });

  it("requests a withdrawal when there is an available balance and a bank account", async () => {
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (init?.method === "POST" && String(url).endsWith("/teacher/wallet/withdraw"))
        return json(200, { id: "p1", amount: 102, currency: "SAR", status: "Pending" });
      if (String(url).includes("/teacher/wallet"))
        return json(200, { ...base, bankAccount: { holderName: "فرج السيد", ibanMasked: "SA•• •••• •••• •••• 7519" }, canWithdraw: true });
      return json(200, empty);
    });
    render(<TeacherArea />);
    await userEvent.click(await screen.findByRole("tab", { name: "المحفظة" }));
    const btn = await screen.findByRole("button", { name: "سحب الرصيد المتاح" });
    expect(btn).toBeEnabled();
    await userEvent.click(btn);

    await vi.waitFor(() =>
      expect(fetchMock.mock.calls.some(c => String(c[0]).endsWith("/teacher/wallet/withdraw") && c[1]?.method === "POST")).toBe(true));
    expect(await screen.findByRole("status")).toHaveTextContent("وصل طلب السحب");
  });
});
