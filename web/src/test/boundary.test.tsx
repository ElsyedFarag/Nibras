import { act, render, screen } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ConnectionBanner, ErrorBoundary, NotFound } from "../boundary";
import { api, ApiError } from "../api";

function Boom(): never { throw new Error("boom"); }

describe("Error boundary", () => {
  beforeEach(() => { vi.spyOn(console, "error").mockImplementation(() => {}); });
  afterEach(() => vi.restoreAllMocks());

  it("shows a clear Arabic fallback instead of a blank page", () => {
    render(<MemoryRouter><ErrorBoundary><Boom /></ErrorBoundary></MemoryRouter>);
    expect(screen.getByRole("alert")).toHaveTextContent("حدث خطأ غير متوقع");
    expect(screen.getByRole("button", { name: "إعادة تحميل الصفحة" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "العودة للرئيسية" })).toHaveAttribute("href", "/");
  });

  it("renders children normally and recovers when the route changes", () => {
    const { rerender } = render(<MemoryRouter><ErrorBoundary resetKey="/a"><Boom /></ErrorBoundary></MemoryRouter>);
    expect(screen.getByRole("alert")).toBeInTheDocument();
    rerender(<MemoryRouter><ErrorBoundary resetKey="/b"><p>سليمة</p></ErrorBoundary></MemoryRouter>);
    expect(screen.getByText("سليمة")).toBeInTheDocument();
  });
});

describe("Not found", () => {
  it("explains and offers a way home", () => {
    render(<MemoryRouter><NotFound /></MemoryRouter>);
    expect(screen.getByRole("heading", { name: "الصفحة غير موجودة" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "العودة للرئيسية" })).toHaveAttribute("href", "/");
  });
});

describe("Connection banner", () => {
  it("appears when the browser goes offline and disappears when it returns", () => {
    render(<ConnectionBanner />);
    expect(screen.queryByRole("status")).toBeNull();
    act(() => { window.dispatchEvent(new Event("offline")); });
    expect(screen.getByRole("status")).toHaveTextContent("لا يوجد اتصال بالإنترنت");
    act(() => { window.dispatchEvent(new Event("online")); });
    expect(screen.queryByRole("status")).toBeNull();
  });
});

describe("API error fallback", () => {
  afterEach(() => vi.unstubAllGlobals());

  it("uses the status text when the JSON body has no message (e.g. a proxy or ProblemDetails reply)", async () => {
    vi.stubGlobal("fetch", vi.fn().mockResolvedValue(new Response(JSON.stringify({ title: "Too Many Requests" }), { status: 429, headers: { "Content-Type": "application/json" } })));
    const e = (await api("GET", "/x", undefined, { anonymous: true }).catch((x: unknown) => x)) as ApiError;
    expect(e.message).toBe("محاولات كثيرة. انتظر قليلًا ثم أعد المحاولة.");
  });
});
