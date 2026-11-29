import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ApiError, api, qs, setAccessToken } from "../api";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

describe("api client", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); setAccessToken(null); });
  afterEach(() => vi.unstubAllGlobals());

  it("sends bearer token, client header and idempotency key", async () => {
    setAccessToken("tok");
    fetchMock.mockResolvedValue(json(201, { id: "1" }));
    await api("POST", "/bookings", { a: 1 }, { idempotencyKey: "k1" });
    const [url, init] = fetchMock.mock.calls[0];
    expect(url).toBe("/api/v1/bookings");
    expect(init.headers.Authorization).toBe("Bearer tok");
    expect(init.headers["Idempotency-Key"]).toBe("k1");
    expect(init.headers["X-Nibras-Client"]).toBe("web");
    expect(init.credentials).toBe("include");
  });

  it("refreshes once on 401 and retries with the new token", async () => {
    setAccessToken("old");
    fetchMock
      .mockResolvedValueOnce(json(401, { message: "x", errors: [] }))
      .mockResolvedValueOnce(json(200, { accessToken: "new", expiresAtUtc: "", user: { id: "u", displayName: "d", roles: [] }, consentRequired: false }))
      .mockResolvedValueOnce(json(200, { ok: true }));
    const r = await api<{ ok: boolean }>("GET", "/me/notifications");
    expect(r.ok).toBe(true);
    expect(fetchMock.mock.calls[1][0]).toBe("/api/v1/auth/refresh");
    expect(fetchMock.mock.calls[2][1].headers.Authorization).toBe("Bearer new");
  });

  it("surfaces server error codes and field messages", async () => {
    fetchMock.mockResolvedValue(json(400, { statusCode: 400, message: "bad", errors: [{ code: "VALIDATION_FAILED", message: "قصير", field: "password" }] }));
    const e = await api("POST", "/auth/register", {}, { anonymous: true }).catch(x => x);
    expect(e).toBeInstanceOf(ApiError);
    expect((e as ApiError).fieldMessage("password")).toBe("قصير");
  });

  it("sends FormData as multipart without forcing a JSON content type", async () => {
    fetchMock.mockResolvedValue(json(201, { id: "d1" }));
    const form = new FormData();
    form.append("documentType", "Qualification");
    await api("POST", "/teacher/documents", form);
    const init = fetchMock.mock.calls[0][1];
    expect(init.body).toBe(form);
    expect(init.headers["Content-Type"]).toBeUndefined();
  });

  it("turns a network failure into a readable Arabic error with status 0", async () => {
    fetchMock.mockRejectedValue(new TypeError("Failed to fetch"));
    const err = (await api("GET", "/x").catch((e: unknown) => e)) as ApiError;
    expect(err).toBeInstanceOf(ApiError);
    expect(err.status).toBe(0);
    expect(err.message).toContain("الاتصال بالخادم");
  });

  it("explains an empty 403 and a gateway 502 instead of a generic text", async () => {
    fetchMock.mockResolvedValueOnce(new Response("", { status: 403 }));
    expect(((await api("GET", "/x").catch((e: unknown) => e)) as ApiError).message).toBe("لا تملك صلاحية تنفيذ هذا الإجراء.");
    fetchMock.mockResolvedValueOnce(new Response("<html>bad gateway</html>", { status: 502 }));
    expect(((await api("GET", "/x").catch((e: unknown) => e)) as ApiError).message).toBe("الخدمة غير متاحة الآن. حاول بعد قليل.");
  });

  it("builds query strings without empty values", () => {
    expect(qs({ a: 1, b: "", c: undefined, d: "x y" })).toBe("?a=1&d=x+y");
    expect(qs({})).toBe("");
  });
});
