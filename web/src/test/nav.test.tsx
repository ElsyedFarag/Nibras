import { act, render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { describe, expect, it, vi } from "vitest";
import { FeedbackProvider } from "../feedback";
import { StaffMenu, UserMenu, DdLink } from "../nav";
import type { UserSummary } from "../types";

const user = { id: "u1", displayName: "سارة", roles: ["Student"], permissions: [] } as unknown as UserSummary;

describe("Navbar menus", () => {
  it("user menu opens, offers a sound switch and logs out, and closes on Escape", async () => {
    const logout = vi.fn();
    render(<MemoryRouter><FeedbackProvider><UserMenu user={user} customer onLogout={logout} /></FeedbackProvider></MemoryRouter>);
    expect(screen.queryByRole("switch")).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: /سارة/ }));
    const sw = screen.getByRole("switch", { name: /أصوات التنبيهات/ });
    const before = sw.getAttribute("aria-checked");
    await userEvent.click(sw);
    expect(sw.getAttribute("aria-checked")).not.toBe(before);
    expect(screen.getByRole("link", { name: "عناويني" })).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "تسجيل الخروج" }));
    expect(logout).toHaveBeenCalled();
    await userEvent.keyboard("{Escape}");
    expect(screen.queryByRole("switch")).not.toBeInTheDocument();
  });

  it("staff menu hides its links until opened", async () => {
    render(<MemoryRouter><StaffMenu><DdLink to="/admin/finance">المالية</DdLink></StaffMenu></MemoryRouter>);
    expect(screen.queryByRole("link", { name: "المالية" })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "الإدارة" }));
    expect(screen.getByRole("link", { name: "المالية" })).toBeInTheDocument();
  });
});

describe("Menu coordination", () => {
  it("opening the user menu tells the mobile nav to close, and opening the nav closes the user menu", async () => {
    const { NAV_CLOSE, NAV_OPEN } = await import("../nav");
    const closed = vi.fn();
    window.addEventListener(NAV_CLOSE, closed);
    render(<MemoryRouter><FeedbackProvider><UserMenu user={user} customer onLogout={() => {}} /></FeedbackProvider></MemoryRouter>);
    await userEvent.click(screen.getByRole("button", { name: /سارة/ }));
    expect(closed).toHaveBeenCalledTimes(1);
    expect(screen.getByRole("switch")).toBeInTheDocument();
    act(() => { window.dispatchEvent(new Event(NAV_OPEN)); });
    expect(screen.queryByRole("switch")).not.toBeInTheDocument();
    window.removeEventListener(NAV_CLOSE, closed);
  });
});
