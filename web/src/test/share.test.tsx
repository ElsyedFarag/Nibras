import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ShareProfile, shareLinks, teacherUrl } from "../share";

describe("Share teacher profile", () => {
  afterEach(() => { Reflect.deleteProperty(navigator, "share"); Reflect.deleteProperty(navigator, "clipboard"); });

  it("builds a clean public url and encoded links", () => {
    expect(teacherUrl("abc", "https://x.test")).toBe("https://x.test/teachers/abc");
    const l = shareLinks("https://x.test/teachers/abc", "نور — مدرس");
    expect(l.whatsapp).toContain("https://wa.me/?text=");
    expect(l.whatsapp).toContain(encodeURIComponent("https://x.test/teachers/abc"));
    expect(l.telegram).toContain("t.me/share/url");
  });

  it("copies the link and shows the field and QR on demand", async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, "clipboard", { value: { writeText }, configurable: true });
    render(<ShareProfile teacherId="t1" name="نور" />);
    await userEvent.click(screen.getByRole("button", { name: "نسخ الرابط" }));
    expect(writeText).toHaveBeenCalledWith(`${window.location.origin}/teachers/t1`);
    expect(screen.queryByRole("img")).toBeNull();
    await userEvent.click(screen.getByRole("button", { name: "باركود QR" }));
    expect(screen.getByRole("img", { name: /باركود/ })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "واتساب" })).toHaveAttribute("rel", "noopener noreferrer");
  });

  it("uses the device share sheet when available", async () => {
    const share = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, "share", { value: share, configurable: true });
    render(<ShareProfile teacherId="t1" name="نور" />);
    await userEvent.click(screen.getByRole("button", { name: "مشاركة" }));
    expect(share).toHaveBeenCalledWith(expect.objectContaining({ url: `${window.location.origin}/teachers/t1` }));
  });
});
