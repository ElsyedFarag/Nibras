import { render, screen } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import type { ReactElement } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AuthProvider } from "../auth";
import { About, Contact, Faq } from "../pages/Info";

const wrap = (ui: ReactElement) => render(<MemoryRouter><AuthProvider>{ui}</AuthProvider></MemoryRouter>);

describe("Info pages", () => {
  beforeEach(() => { vi.stubGlobal("fetch", vi.fn().mockResolvedValue(new Response("{}", { status: 401 }))); });
  afterEach(() => vi.unstubAllGlobals());

  it("About explains how to find a nearby teacher and has a search link", () => {
    wrap(<About />);
    expect(screen.getByRole("heading", { name: "عن نبراس" })).toBeInTheDocument();
    expect(screen.getByText("المدينة والحي", { selector: "strong" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "ابحث عن مدرس" })).toHaveAttribute("href", "/");
  });

  it("FAQ lists answers that match the cancellation policy", () => {
    wrap(<Faq />);
    expect(screen.getByText("كم أسترد عند الإلغاء؟")).toBeInTheDocument();
    expect(screen.getAllByText(/24 ساعة/).length).toBeGreaterThan(0);
  });

  it("Contact points anonymous visitors to sign in for support", async () => {
    wrap(<Contact />);
    expect(await screen.findByRole("link", { name: "سجّل الدخول للدعم" })).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "تواصل معنا" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "سجّل الدخول للدعم" })).toHaveAttribute("href", "/login");
  });
});
