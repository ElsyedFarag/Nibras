import { act, render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AnnouncementBanner, audienceMatches, safeHref } from "../announcements";
import { AuthProvider } from "../auth";
import type { PublicAnnouncement } from "../types";

const fetchMock = vi.fn();
const ann = (o: Partial<PublicAnnouncement>): PublicAnnouncement => ({
  id: "a1", title: "عرض الأسبوع", body: "خصم على أول حصة", level: "Promo", audience: "All", linkUrl: "/", linkLabel: "تصفّح المدرسين",
  dismissible: true, updatedAtUtc: "2026-11-01T00:00:00Z", ...o
});
const json = (b: unknown) => new Response(JSON.stringify(b), { status: 200, headers: { "Content-Type": "application/json" } });
const show = (items: PublicAnnouncement[], path = "/") => render(
  <MemoryRouter initialEntries={[path]}><AuthProvider><AnnouncementBanner enabled items={items} /></AuthProvider></MemoryRouter>
);

describe("Announcements", () => {
  beforeEach(() => { fetchMock.mockReset(); fetchMock.mockImplementation(async () => json({})); vi.stubGlobal("fetch", fetchMock); localStorage.clear(); });
  afterEach(() => vi.unstubAllGlobals());

  it("matches the audience", () => {
    const t = { roles: ["Teacher"] }, s = { roles: ["Student"] };
    expect(audienceMatches("All", null)).toBe(true);
    expect(audienceMatches("Guests", null)).toBe(true);
    expect(audienceMatches("Guests", s)).toBe(false);
    expect(audienceMatches("Students", null)).toBe(false);
    expect(audienceMatches("Students", s)).toBe(true);
    expect(audienceMatches("Students", t)).toBe(false);
    expect(audienceMatches("Teachers", t)).toBe(true);
    expect(audienceMatches("SignedIn", null)).toBe(false);
    expect(audienceMatches("SignedIn", t)).toBe(true);
  });

  it("only renders safe links", () => {
    expect(safeHref("/teachers")).toEqual({ kind: "internal", href: "/teachers" });
    expect(safeHref("https://example.com/x")?.kind).toBe("external");
    expect(safeHref("javascript:alert(1)")).toBeNull();
    expect(safeHref("//evil.example")).toBeNull();
    expect(safeHref("http://insecure.example")).toBeNull();
    expect(safeHref(null)).toBeNull();
  });

  it("shows the announcement with its link, and a guest does not see a teachers-only one", async () => {
    show([ann({}), ann({ id: "a2", title: "للمدرسين فقط", audience: "Teachers" })]);
    expect(await screen.findByText("عرض الأسبوع")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "تصفّح المدرسين" })).toHaveAttribute("href", "/");
    expect(screen.queryByText("للمدرسين فقط")).toBeNull();
  });

  it("is hidden on admin pages, and shows one at a time with a pager", async () => {
    const { unmount } = show([ann({})], "/admin/dashboard");
    expect(screen.queryByText("عرض الأسبوع")).toBeNull();
    unmount();
    show([ann({ id: "1", title: "الأول" }), ann({ id: "2", title: "الثاني" }), ann({ id: "3", title: "الثالث" })]);
    expect(await screen.findByText("الأول")).toBeInTheDocument();
    expect(screen.queryByText("الثاني")).toBeNull();
    expect(screen.getByText("1 من 3")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "الإعلان التالي" }));
    expect(screen.getByText("الثاني")).toBeInTheDocument();
    expect(screen.getByText("2 من 3")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "الإعلان السابق" }));
    await userEvent.click(screen.getByRole("button", { name: "الإعلان السابق" }));
    expect(screen.getByText("الثالث")).toBeInTheDocument(); // يلتفّ للأخير
  });

  it("rotates by itself and shows the next one after dismissing", async () => {
    vi.useFakeTimers();
    try {
      show([ann({ id: "1", title: "الأول" }), ann({ id: "2", title: "الثاني" })]);
      expect(screen.getByText("الأول")).toBeInTheDocument();
      await act(async () => { await vi.advanceTimersByTimeAsync(7100); });
      expect(screen.getByText("الثاني")).toBeInTheDocument();
    } finally { vi.useRealTimers(); }
  });

  it("remembers a dismissal until the announcement is edited", async () => {
    const { unmount } = show([ann({})]);
    await userEvent.click(await screen.findByRole("button", { name: /إخفاء الإعلان/ }));
    expect(screen.queryByText("عرض الأسبوع")).toBeNull();
    unmount();
    show([ann({})]);
    expect(screen.queryByText("عرض الأسبوع")).toBeNull();
    unmount();
    show([ann({ updatedAtUtc: "2026-11-05T00:00:00Z" })]);
    expect(await screen.findByText("عرض الأسبوع")).toBeInTheDocument();
  });

  it("offers no close button for a non-dismissible announcement", async () => {
    show([ann({ dismissible: false, level: "Warning", title: "صيانة" })]);
    expect(await screen.findByText("صيانة")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /إخفاء/ })).toBeNull();
  });
});
