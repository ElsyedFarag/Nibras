import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { Bookings } from "../pages/Bookings";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const completed = {
  id: "b1", status: "Completed", viewerRole: "Student", teacherId: "t", teacherDisplayName: "أ. سارة", studentDisplayName: "أحمد",
  subjectNameAr: "الرياضيات", stageNameAr: "ثانوي", mode: "Online", startUtc: "2030-01-01T10:00:00Z", endUtc: "2030-01-01T11:00:00Z",
  startLocal: "", endLocal: "", price: 100, travelFee: 0, total: 100, currency: "SAR", expiresAtUtc: null, statusReason: null,
  startCode: null, refundAmount: null, createdAtUtc: "2029-12-31T10:00:00Z"
};

describe("Completed booking actions", () => {
  const fetchMock = vi.fn();
  beforeEach(() => {
    vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset();
    fetchMock.mockImplementation(async (_url: string, init?: RequestInit) =>
      init?.method === "POST" ? json(201, {}) : json(200, { items: [completed], page: 1, pageSize: 50, totalCount: 1 }));
  });
  afterEach(() => vi.unstubAllGlobals());

  const open = () => render(<MemoryRouter><Bookings /></MemoryRouter>);

  it("sends the chosen rating and comment", async () => {
    open();
    await userEvent.click(await screen.findByRole("button", { name: "قيّم المدرس" }));
    await userEvent.selectOptions(screen.getByLabelText("تقييمك للمدرس"), "4");
    await userEvent.type(screen.getByLabelText(/تعليق/), "شرح واضح");
    await userEvent.click(screen.getByRole("button", { name: "إرسال التقييم" }));

    const call = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/bookings/b1/reviews"));
    expect(call).toBeTruthy();
    expect(JSON.parse(call![1].body)).toEqual({ rating: 4, comment: "شرح واضح" });
    expect(await screen.findByText("شكرًا لتقييمك.")).toBeInTheDocument();
  });

  it("opens a dispute only once the details are long enough", async () => {
    open();
    await userEvent.click(await screen.findByRole("button", { name: "أبلغ عن مشكلة" }));
    const submit = screen.getByRole("button", { name: "فتح النزاع" });
    expect(submit).toBeDisabled();

    await userEvent.type(screen.getByLabelText("التفاصيل"), "المدرس لم يحضر في الموعد");
    expect(submit).toBeEnabled();
    await userEvent.click(submit);

    const call = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/bookings/b1/disputes") && c[1]?.method === "POST");
    expect(JSON.parse(call![1].body)).toEqual({ reason: "LessonNotHeld", details: "المدرس لم يحضر في الموعد" });
  });
});
