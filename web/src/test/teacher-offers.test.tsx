import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { TeacherArea } from "../pages/TeacherArea";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const live = { id: "o1", subjectId: 1, subjectNameAr: "الرياضيات", stageId: 2, stageNameAr: "ثانوي", mode: "Online", price: 100, currency: "SAR", durationMinutes: 60 };
const profile = (extra: object = {}) => ({
  userId: "t", displayName: "م", legalName: "م", bio: "", experience: "", qualification: "", languages: ["ar"], lessonModes: "Online",
  status: "Approved", isPublished: true, statusReason: null, offers: [live], submitBlockers: [], documents: [], serviceAreas: [], ...extra
});
const subjects = [{ id: 1, nameAr: "الرياضيات", nameEn: "Math", category: "", isActive: true }, { id: 2, nameAr: "الفيزياء", nameEn: "Physics", category: "", isActive: true }];
const stages = [{ id: 2, nameAr: "ثانوي", nameEn: "Secondary", track: null, sortOrder: 1, isActive: true }];

describe("Teacher offers tab", () => {
  const fetchMock = vi.fn();
  let current = profile();
  beforeEach(() => {
    vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); current = profile();
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      const u = String(url);
      if (u.endsWith("/teacher/subjects") && init?.method === "PUT") {
        const offers = JSON.parse(String(init.body)).offers;
        current = profile({ pendingChange: { id: "c1", payload: { offers }, createdAtUtc: "2030-01-01T00:00:00Z" } });
        return json(200, current);
      }
      if (u.endsWith("/teacher/profile")) return json(200, current);
      if (u.endsWith("/subjects")) return json(200, subjects);
      if (u.endsWith("/education-stages")) return json(200, stages);
      return json(200, { items: [], page: 1, pageSize: 50, totalCount: 0 });
    });
  });
  afterEach(() => vi.unstubAllGlobals());

  const openTab = async () => { render(<TeacherArea />); await userEvent.click(screen.getByRole("tab", { name: "المواد والأسعار" })); };

  it("tells an approved teacher that a change waits for approval and keeps building on the proposed list", async () => {
    await openTab();
    await userEvent.selectOptions(await screen.findByLabelText("المادة"), "2");
    await userEvent.selectOptions(screen.getByLabelText("المرحلة"), "2");
    await userEvent.click(screen.getByRole("button", { name: "إضافة" }));

    expect(await screen.findByText(/بانتظار موافقة الإدارة/)).toBeInTheDocument();
    expect(await screen.findAllByText("مقترح")).toHaveLength(2); // القائمة المقترحة: المادة القديمة + الجديدة
    const put = fetchMock.mock.calls.find(c => c[1]?.method === "PUT")!;
    expect(JSON.parse(put[1].body).offers).toHaveLength(2);
  });

  it("edits an offer price in place", async () => {
    await openTab();
    await userEvent.click(await screen.findByRole("button", { name: "تعديل" }));
    const price = screen.getByLabelText("السعر (ر.س)");
    await userEvent.clear(price); await userEvent.type(price, "150");
    await userEvent.click(screen.getByRole("button", { name: "حفظ التعديل" }));

    const put = fetchMock.mock.calls.find(c => c[1]?.method === "PUT")!;
    expect(JSON.parse(put[1].body).offers).toEqual([{ subjectId: 1, stageId: 2, mode: "Online", price: 150, durationMinutes: 60 }]);
  });

  it("deletes an offer", async () => {
    await openTab();
    await userEvent.click(await screen.findByRole("button", { name: "حذف" }));
    const put = fetchMock.mock.calls.find(c => c[1]?.method === "PUT")!;
    expect(JSON.parse(put[1].body).offers).toEqual([]);
  });
});
