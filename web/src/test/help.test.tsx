import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AuthProvider } from "../auth";
import { Help } from "../pages/Help";
import { norm, searchHelp } from "../helpContent";

const setup = (entry = "/help") => {
  vi.stubGlobal("fetch", vi.fn().mockResolvedValue(new Response("{}", { status: 401 })));
  render(<MemoryRouter initialEntries={[entry]}><AuthProvider><Help /></AuthProvider></MemoryRouter>);
};

describe("Help center", () => {
  beforeEach(() => { Element.prototype.scrollIntoView = vi.fn(); });
  afterEach(() => vi.unstubAllGlobals());

  it("normalizes Arabic letters so variants match", () => {
    expect(norm("الإلغاء")).toBe(norm("الالغاء"));
    expect(searchHelp("استرداد").length).toBeGreaterThan(0);
    expect(searchHelp("زززززز")).toHaveLength(0);
  });

  it("filters articles by search text and shows the support fallback", async () => {
    setup();
    expect(screen.getByText("كم أسترد عند الإلغاء؟")).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText("ابحث في المساعدة"), "لوحة ولي الأمر");
    expect(screen.getByText("ماذا أرى في لوحة ولي الأمر؟")).toBeInTheDocument();
    expect(screen.queryByText("كم أسترد عند الإلغاء؟")).not.toBeInTheDocument();
    expect(screen.getByRole("link", { name: "سجّل الدخول للدعم" })).toHaveAttribute("href", "/login");
  });

  it("shows an empty message when nothing matches", async () => {
    setup();
    await userEvent.type(screen.getByLabelText("ابحث في المساعدة"), "ززززز");
    expect(screen.getByText(/لا نتائج/)).toBeInTheDocument();
  });

  it("filters by category", async () => {
    setup();
    await userEvent.click(screen.getByRole("button", { name: /أولياء الأمور/ }));
    expect(screen.getByText("كيف أضيف ابني أو ابنتي؟")).toBeInTheDocument();
    expect(screen.queryByText("كيف أحجز حصة؟")).not.toBeInTheDocument();
  });

  it("opens the article named in the URL hash", () => {
    setup("/help#refund-amount");
    expect(document.getElementById("refund-amount")).toHaveAttribute("open");
  });
});
