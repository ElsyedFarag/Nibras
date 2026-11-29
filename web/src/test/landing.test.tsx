import { render, screen } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AuthProvider } from "../auth";
import { Landing } from "../pages/Landing";

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
const teacher = { id: "t1", displayName: "نور", bioExcerpt: "خبرة", gender: null, modes: "Home", subjects: [], minPrice: 80, currency: "SAR", ratingAverage: 4.5, ratingCount: 3, isVerified: true, nextAvailableUtc: null, hasAvatar: false };

describe("Subject and city landing page", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { fetchMock.mockReset(); vi.stubGlobal("fetch", fetchMock); });
  afterEach(() => vi.unstubAllGlobals());

  function setup(path: string, teachers: unknown[]) {
    fetchMock.mockImplementation(async (url: string) => {
      if (url.endsWith("/auth/refresh")) return json({ message: "x" }, 401);
      if (url.includes("/subjects")) return json([{ id: 5, nameAr: "الرياضيات", nameEn: "Math", category: "x" }]);
      if (url.includes("/cities")) return json([{ id: 7, nameAr: "مدينة تجريبية", nameEn: "Test" }]);
      if (url.includes("/teachers")) return json({ items: teachers, page: 1, pageSize: 12, totalCount: teachers.length });
      return json({});
    });
    render(<MemoryRouter initialEntries={[path]}><AuthProvider><Routes>
      <Route path="/tutors/:subjectId" element={<Landing />} /><Route path="/tutors/:subjectId/:cityId" element={<Landing />} />
    </Routes></AuthProvider></MemoryRouter>);
  }

  it("shows the keyword heading, the teachers and a link to the filtered search", async () => {
    setup("/tutors/5/7", [teacher]);
    expect(await screen.findByRole("heading", { level: 1, name: "مدرس الرياضيات في مدينة تجريبية" })).toBeInTheDocument();
    expect(await screen.findByRole("link", { name: "نور" })).toHaveAttribute("href", "/teachers/t1");
    expect(screen.getByRole("link", { name: "عرض كل النتائج مع المرشحات" })).toHaveAttribute("href", "/?subjectId=5&cityId=7");
    expect(document.title).toContain("مدرس الرياضيات في مدينة تجريبية");
  });

  it("marks empty combinations noindex and says so", async () => {
    setup("/tutors/5", []);
    expect(await screen.findByText(/لا يوجد مدرسون/)).toBeInTheDocument();
    expect(document.querySelector('meta[name="robots"]')).toHaveAttribute("content", "noindex");
  });

  it("shows not-found for an unknown subject", async () => {
    setup("/tutors/99", []);
    expect(await screen.findByText("لم نعثر على هذه الصفحة.", { exact: false })).toBeInTheDocument();
  });
});
