import { act, render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { InstallPrompt, initInstall, isIosSafari } from "../install";

describe("Install prompt", () => {
  beforeEach(() => { localStorage.clear(); initInstall(); });
  afterEach(() => vi.restoreAllMocks());

  it("stays hidden until the browser says the app is installable", () => {
    render(<InstallPrompt />);
    expect(screen.queryByRole("button", { name: "تثبيت" })).toBeNull();
  });

  it("offers installation, calls the native prompt once and then hides", async () => {
    render(<InstallPrompt />);
    const prompt = vi.fn().mockResolvedValue(undefined);
    const evt = Object.assign(new Event("beforeinstallprompt", { cancelable: true }), { prompt, userChoice: Promise.resolve({ outcome: "accepted" as const }) });
    act(() => { window.dispatchEvent(evt); });
    expect(evt.defaultPrevented).toBe(true);
    await userEvent.setup().click(await screen.findByRole("button", { name: "تثبيت" }));
    expect(prompt).toHaveBeenCalledOnce();
    await vi.waitFor(() => expect(screen.queryByRole("button", { name: "تثبيت" })).toBeNull());
    expect(localStorage.getItem("nibras.install.dismissedAt")).not.toBeNull();
  });

  it("can be dismissed with 'later' and is then remembered", async () => {
    const { unmount } = render(<InstallPrompt />);
    const evt = Object.assign(new Event("beforeinstallprompt", { cancelable: true }), { prompt: vi.fn(), userChoice: Promise.resolve({ outcome: "dismissed" as const }) });
    act(() => { window.dispatchEvent(evt); });
    await userEvent.setup().click(await screen.findByRole("button", { name: "إخفاء" }));
    expect(screen.queryByRole("button", { name: "تثبيت" })).toBeNull();
    unmount();
    render(<InstallPrompt />);
    expect(screen.queryByRole("complementary")).toBeNull();
  });

  it("recognises iOS Safari but not other iOS browsers", () => {
    expect(isIosSafari("Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 Version/17.0 Mobile/15E148 Safari/604.1")).toBe(true);
    expect(isIosSafari("Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 CriOS/120.0 Mobile/15E148 Safari/604.1")).toBe(false);
    expect(isIosSafari("Mozilla/5.0 (Linux; Android 14) Chrome/120 Mobile Safari/537.36")).toBe(false);
  });
});
