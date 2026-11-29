import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { PackageBuy } from "../pages/PackageBuy";
import { TeacherPackages } from "../pages/TeacherPackages";

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const pkg = {
  id: "p1", teacherId: "t1", subjectId: 1, subjectNameAr: "الرياضيات", stageId: 2, stageNameAr: "المتوسط", mode: "Online",
  sessions: 3, discountPercent: 10, durationMinutes: 60, listPricePerSession: 100, pricePerSession: 90,
  listTotal: 300, total: 270, savings: 30, currency: "SAR", isActive: true
};
const slot = (n: number) => ({
  slotId: `s${n}`, startUtc: `2030-01-0${n}T10:00:00Z`, endUtc: `2030-01-0${n}T11:00:00Z`,
  startLocal: `2030-01-0${n}T13:00:00`, endLocal: `2030-01-0${n}T14:00:00`, durationMinutes: 60, mode: "Online"
});

describe("Packages", () => {
  const fetchMock = vi.fn();
  beforeEach(() => {
    vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset();
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      const u = String(url);
      if (init?.method === "POST" && u.includes("/bookings/package")) return json({ seriesId: "x", bookings: [{ id: "b1" }], replayed: false }, 201);
      if (init?.method === "POST" && u.includes("/teacher/packages")) return json(pkg, 201);
      if (u.includes("/teachers/t1/packages")) return json([pkg]);
      if (u.includes("/teachers/t1/availability")) return json([slot(1), slot(2), slot(3), slot(4)]);
      if (u.includes("/teacher/packages")) return json([pkg]);
      if (u.includes("/teacher/profile")) return json({
        userId: "t1", displayName: "م", legalName: "م", bio: "", experience: "", qualification: "", status: "Approved", submitBlockers: [],
        offers: [{ id: "o1", subjectId: 1, subjectNameAr: "الرياضيات", stageId: 2, stageNameAr: "المتوسط", mode: "Online", price: 100, currency: "SAR", durationMinutes: 60 }]
      });
      return json([]);
    });
  });
  afterEach(() => vi.unstubAllGlobals());

  it("student must pick exactly the package's session count, then books all at once", async () => {
    render(<MemoryRouter><PackageBuy teacherId="t1" beneficiaryId="" /></MemoryRouter>);
    await userEvent.click(await screen.findByRole("button", { name: /3 حصص/ }));
    const buy = await screen.findByRole("button", { name: /احجز الباقة/ });
    expect(buy).toBeDisabled();

    const boxes = await screen.findAllByRole("checkbox");
    await userEvent.click(boxes[0]); await userEvent.click(boxes[1]);
    expect(buy).toBeDisabled();
    await userEvent.click(boxes[2]);
    expect(buy).toBeEnabled();
    expect(boxes[3]).toBeDisabled(); // لا يتجاوز العدد

    await userEvent.click(buy);
    await waitFor(() => expect(fetchMock.mock.calls.some(c => String(c[0]).includes("/bookings/package"))).toBe(true));
    const call = fetchMock.mock.calls.find(c => String(c[0]).includes("/bookings/package"))!;
    expect(JSON.parse(call[1].body)).toMatchObject({ packageId: "p1", slotIds: ["s1", "s2", "s3"], addressId: null });
  });

  it("renders nothing when the teacher has no packages", async () => {
    fetchMock.mockImplementation(async () => json([]));
    const { container } = render(<MemoryRouter><PackageBuy teacherId="t1" beneficiaryId="" /></MemoryRouter>);
    await waitFor(() => expect(fetchMock).toHaveBeenCalled());
    expect(container.querySelector(".package-box")).toBeNull();
  });

  it("teacher sees existing packages with prices and can create one", async () => {
    render(<MemoryRouter><TeacherPackages /></MemoryRouter>);
    expect(await screen.findByText(/3 حصص — الرياضيات/)).toBeInTheDocument();
    await userEvent.click(await screen.findByRole("button", { name: "إضافة الباقة" }));
    await waitFor(() => expect(fetchMock.mock.calls.some(c => c[1]?.method === "POST")).toBe(true));
    const call = fetchMock.mock.calls.find(c => c[1]?.method === "POST")!;
    expect(call[0]).toContain("/teacher/packages");
    expect(JSON.parse(call[1].body)).toMatchObject({ subjectId: 1, stageId: 2, mode: "Online", sessions: 4, discountPercent: 10, isActive: true });
  });
});
