import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { FilterChips, Pager } from "../pager";
import { Bookings } from "../pages/Bookings";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
const page = (n: number, total: number, size = 10) => ({ items: Array.from({ length: Math.min(size, Math.max(0, total - (n - 1) * size)) }, (_, i) => ({ id: String(i) })), page: n, pageSize: size, totalCount: total });

describe("Pager", () => {
  beforeEach(() => { Element.prototype.scrollIntoView = vi.fn(); });

  it("shows the range and moves between pages", async () => {
    const onPage = vi.fn();
    render(<Pager data={page(2, 25)} page={2} pageSize={10} onPage={onPage} />);
    expect(screen.getByText(/صفحة 2 من 3/)).toBeInTheDocument();
    expect(screen.getByText(/عرض 11–20 من 25/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "التالي" }));
    expect(onPage).toHaveBeenCalledWith(3);
    await userEvent.click(screen.getByRole("button", { name: "السابق" }));
    expect(onPage).toHaveBeenCalledWith(1);
  });

  it("disables previous on the first page and next on the last", () => {
    const { rerender } = render(<Pager data={page(1, 25)} page={1} pageSize={10} onPage={() => {}} />);
    expect(screen.getByRole("button", { name: "السابق" })).toBeDisabled();
    rerender(<Pager data={page(3, 25)} page={3} pageSize={10} onPage={() => {}} />);
    expect(screen.getByRole("button", { name: "التالي" })).toBeDisabled();
  });

  it("hides the controls when everything fits on one page", () => {
    render(<Pager data={page(1, 4)} page={1} pageSize={10} onPage={() => {}} />);
    expect(screen.queryByRole("navigation", { name: "الصفحات" })).toBeNull();
    expect(screen.getByText("4 نتيجة")).toBeInTheDocument();
  });

  it("steps back when the current page no longer exists", () => {
    const onPage = vi.fn();
    render(<Pager data={page(3, 20)} page={3} pageSize={10} onPage={onPage} />);
    expect(onPage).toHaveBeenCalledWith(2);
  });
});

describe("FilterChips", () => {
  it("marks the active chip and reports changes", async () => {
    const onChange = vi.fn();
    render(<FilterChips label="تصفية" value="a" onChange={onChange} options={[{ value: "a", label: "الكل" }, { value: "b", label: "مؤكدة" }]} />);
    expect(screen.getByRole("button", { name: "الكل" })).toHaveAttribute("aria-pressed", "true");
    await userEvent.click(screen.getByRole("button", { name: "مؤكدة" }));
    expect(onChange).toHaveBeenCalledWith("b");
  });
});

describe("Bookings filter and paging", () => {
  const fetchMock = vi.fn();
  beforeEach(() => {
    Element.prototype.scrollIntoView = vi.fn();
    vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset();
    fetchMock.mockImplementation(async (url: string) => {
      const u = new URL(String(url), "http://x");
      return json(200, { items: [], page: Number(u.searchParams.get("page") ?? 1), pageSize: 10, totalCount: 50 });
    });
  });
  afterEach(() => vi.unstubAllGlobals());

  const lastUrl = () => String(fetchMock.mock.calls.at(-1)![0]);

  it("asks the server for the chosen status and resets to page 1", async () => {
    render(<MemoryRouter initialEntries={["/bookings?page=3"]}><Bookings /></MemoryRouter>);
    await vi.waitFor(() => expect(lastUrl()).toContain("page=3"));
    await userEvent.click(screen.getByRole("button", { name: "مؤكدة" }));
    await vi.waitFor(() => expect(lastUrl()).toContain("status=Confirmed"));
    expect(lastUrl()).toContain("page=1");
    expect(await screen.findByText("لا حجوزات بهذه الحالة.")).toBeInTheDocument();
  });

  it("ignores an unknown status in the address", async () => {
    render(<MemoryRouter initialEntries={["/bookings?status=Hacked"]}><Bookings /></MemoryRouter>);
    await vi.waitFor(() => expect(fetchMock).toHaveBeenCalled());
    expect(lastUrl()).not.toContain("status=");
  });
});
