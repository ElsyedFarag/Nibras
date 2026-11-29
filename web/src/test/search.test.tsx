import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { Search } from "../pages/Search";

const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { "Content-Type": "application/json" } });

describe("Search filters", () => {
  const fetchMock = vi.fn();
  beforeEach(() => {
    vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset();
    fetchMock.mockImplementation(async (url: string) =>
      String(url).includes("/teachers") ? json({ items: [], page: 1, pageSize: 12, totalCount: 0 }) : json([]));
  });
  afterEach(() => vi.unstubAllGlobals());

  it("sends text, price, rating, language and availability to the API", async () => {
    render(<MemoryRouter><Search /></MemoryRouter>);
    await userEvent.type(screen.getByLabelText("ابحث بالاسم أو المادة"), "نور");
    await userEvent.selectOptions(screen.getByLabelText("أعلى سعر"), "100");
    await userEvent.selectOptions(screen.getByLabelText("التقييم"), "4");
    await userEvent.selectOptions(screen.getByLabelText("لغة التدريس"), "en");
    await userEvent.click(screen.getByRole("checkbox", { name: "متاح للحجز فقط" }));

    await vi.waitFor(() => {
      const last = String(fetchMock.mock.calls.filter(c => String(c[0]).includes("/teachers")).at(-1)![0]);
      expect(last).toContain("q=%D9%86%D9%88%D8%B1");
      expect(last).toContain("maxPrice=100");
      expect(last).toContain("minRating=4");
      expect(last).toContain("language=en");
      expect(last).toContain("availableOnly=true");
    });
  });
});
