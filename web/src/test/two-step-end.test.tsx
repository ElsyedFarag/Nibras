import { render, screen } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { Bookings } from "../pages/Bookings";
import { TeacherArea } from "../pages/TeacherArea";

const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { "Content-Type": "application/json" } });
const base = {
  id: "b1", status: "InProgress", viewerRole: "Student", teacherId: "t", teacherDisplayName: "أ. سارة", studentDisplayName: "أحمد",
  subjectNameAr: "الرياضيات", stageNameAr: "ثانوي", mode: "Online", startUtc: "2030-01-01T10:00:00Z", endUtc: "2030-01-01T11:00:00Z",
  startLocal: "", endLocal: "", price: 100, travelFee: 0, total: 100, currency: "SAR", expiresAtUtc: null, statusReason: null,
  startCode: null, refundAmount: null, createdAtUtc: "2029-12-31T10:00:00Z"
};

describe("Two-step lesson end", () => {
  const fetchMock = vi.fn();
  let item = { ...base, teacherEnded: false };
  beforeEach(() => {
    vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); item = { ...base, teacherEnded: false };
    fetchMock.mockImplementation(async () => json({ items: [item], page: 1, pageSize: 50, totalCount: 1 }));
  });
  afterEach(() => vi.unstubAllGlobals());

  it("student: confirm stays disabled until the teacher ends the lesson", async () => {
    const { unmount } = render(<MemoryRouter><Bookings /></MemoryRouter>);
    expect(await screen.findByRole("button", { name: "أؤكد اكتمال الحصة" })).toBeDisabled();
    expect(screen.getByText(/بعد أن ينهي المدرس الحصة/)).toBeInTheDocument();
    unmount();

    item = { ...base, teacherEnded: true };
    render(<MemoryRouter><Bookings /></MemoryRouter>);
    expect(await screen.findByRole("button", { name: "أؤكد اكتمال الحصة" })).toBeEnabled();
  });

  it("teacher: the end button disappears after ending and a waiting note appears", async () => {
    item = { ...base, viewerRole: "Teacher", teacherEnded: true };
    render(<TeacherArea />);
    expect(await screen.findByText(/بانتظار تأكيد الطالب/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "إنهاء الحصة" })).toBeNull();
  });
});
