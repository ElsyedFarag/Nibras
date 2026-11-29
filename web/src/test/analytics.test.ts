import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { _resetTrackingForTests, track } from "../analytics";

describe("anonymous funnel tracking", () => {
  const fetchMock = vi.fn().mockResolvedValue(new Response(null, { status: 204 }));
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockClear(); _resetTrackingForTests(); });
  afterEach(() => { vi.unstubAllGlobals(); Reflect.deleteProperty(navigator, "doNotTrack"); window.history.pushState({}, "", "/"); });

  it("does nothing during tests unless forced, so other tests see no extra requests", () => {
    track("visit");
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it("sends only the event name, once per session per event", () => {
    track("visit", { force: true });
    track("visit", { force: true });
    track("search", { force: true });
    expect(fetchMock).toHaveBeenCalledTimes(2);
    const [url, init] = fetchMock.mock.calls[0];
    expect(url).toBe("/api/v1/analytics/event");
    expect(JSON.parse(init.body)).toEqual({ event: "visit" });
    expect(init.credentials).toBeUndefined(); // بلا كوكي
  });

  it("respects Do Not Track", () => {
    Object.defineProperty(navigator, "doNotTrack", { value: "1", configurable: true });
    track("visit", { force: true });
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it("is not sent from admin pages", () => {
    window.history.pushState({}, "", "/admin/finance");
    track("visit", { force: true });
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it("never throws when the request fails", () => {
    fetchMock.mockRejectedValueOnce(new Error("offline"));
    expect(() => track("teacher_view", { force: true })).not.toThrow();
  });
});
