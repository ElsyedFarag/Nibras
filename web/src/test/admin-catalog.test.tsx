import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AdminCatalog } from "../pages/AdminCatalog";

const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { "Content-Type": "application/json" } });

describe("Admin catalog", () => {
  const fetchMock = vi.fn();
  beforeEach(() => {
    vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset();
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      const u = String(url);
      if (init?.method === "PUT") return json({});
      if (u.includes("/admin/catalog/subjects")) return json([
        { id: 1, nameAr: "الرياضيات", nameEn: "Math", category: "مواد دراسية", isActive: true },
        { id: 2, nameAr: "الكيمياء", nameEn: "Chemistry", category: "مواد دراسية", isActive: false }]);
      if (u.includes("/admin/catalog/cities")) return json([{ id: 7, nameAr: "الجبيل", nameEn: "Jubail", isActive: true }]);
      if (u.includes("/admin/catalog/districts")) return json([{ id: 9, cityId: 7, nameAr: "الفناتير", nameEn: "Fanateer", isActive: true }]);
      return json([]);
    });
  });
  afterEach(() => vi.unstubAllGlobals());

  const putCalls = () => fetchMock.mock.calls.filter(c => c[1]?.method === "PUT");

  it("shows disabled subjects too and re-enables one", async () => {
    render(<MemoryRouter><AdminCatalog /></MemoryRouter>);
    expect(await screen.findByText("الكيمياء")).toBeInTheDocument();
    expect(screen.getByText("معطّل")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "تفعيل" }));
    await waitFor(() => expect(putCalls().length).toBe(1));
    expect(putCalls()[0][0]).toContain("/admin/catalog/subjects");
    expect(JSON.parse(putCalls()[0][1].body)).toMatchObject({ id: 2, nameAr: "الكيمياء", isActive: true });
  });

  it("adds a new subject with a null id", async () => {
    render(<MemoryRouter><AdminCatalog /></MemoryRouter>);
    await screen.findByText("الرياضيات");
    await userEvent.type(screen.getByLabelText("الاسم بالعربية"), "الأحياء");
    await userEvent.type(screen.getByLabelText("الاسم بالإنجليزية"), "Biology");
    await userEvent.type(screen.getByLabelText(/التصنيف/), "مواد دراسية");
    await userEvent.click(screen.getByRole("button", { name: "إضافة" }));
    await waitFor(() => expect(putCalls().length).toBe(1));
    expect(JSON.parse(putCalls()[0][1].body)).toEqual({ id: null, isActive: true, nameAr: "الأحياء", nameEn: "Biology", category: "مواد دراسية" });
  });

  it("districts need a city first and are saved under it", async () => {
    render(<MemoryRouter><AdminCatalog /></MemoryRouter>);
    await userEvent.click(await screen.findByRole("tab", { name: "الأحياء" }));
    expect(await screen.findByText("اختر مدينة لعرض أحيائها.")).toBeInTheDocument();
    await userEvent.selectOptions(await screen.findByLabelText("المدينة"), "7");
    expect(await screen.findByText("الفناتير")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "تعطيل" }));
    await waitFor(() => expect(putCalls().length).toBe(1));
    expect(putCalls()[0][0]).toContain("/admin/catalog/districts");
    expect(JSON.parse(putCalls()[0][1].body)).toMatchObject({ id: 9, cityId: 7, isActive: false });
  });
});
