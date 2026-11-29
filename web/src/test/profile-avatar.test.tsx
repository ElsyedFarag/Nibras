import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AuthProvider } from "../auth";
import { ProfilePage } from "../pages/Profile";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const me = (extra: object = {}) => ({
  id: "u1", fullName: "سارة محمد", displayName: "سارة", gender: null, cityId: null, locale: "ar",
  email: "sara@example.com", phoneNumber: null, roles: ["Student"], hasAvatar: false, avatarVersion: null, ...extra
});

describe("Profile page and avatar", () => {
  const fetchMock = vi.fn();
  let profile = me();
  beforeEach(() => {
    vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); profile = me();
    vi.stubGlobal("URL", Object.assign(URL, { createObjectURL: () => "blob:avatar", revokeObjectURL: () => {} }));
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      const u = String(url);
      if (u.endsWith("/auth/refresh")) return json(200, { accessToken: "t", expiresAtUtc: "2030-01-01T00:00:00Z", consentRequired: false, user: { id: "u1", displayName: "سارة", roles: ["Student"] } });
      if (u.endsWith("/me/avatar") && init?.method === "PUT") { profile = me({ hasAvatar: true, avatarVersion: 1 }); return json(200, profile); }
      if (u.endsWith("/me/avatar") && init?.method === "DELETE") { profile = me(); return json(200, profile); }
      if (u.endsWith("/me/profile") && init?.method === "PUT") return json(200, profile);
      if (u.endsWith("/me/profile")) return json(200, profile);
      if (u.endsWith("/cities")) return json(200, [{ id: 1, nameAr: "الجبيل الصناعية", nameEn: "Jubail", isActive: true }]);
      return json(200, {});
    });
  });
  afterEach(() => vi.unstubAllGlobals());

  const open = async () => {
    render(<MemoryRouter><AuthProvider><ProfilePage /></AuthProvider></MemoryRouter>);
    await screen.findByText("سارة محمد");
  };

  it("shows identity, roles and contact details", async () => {
    await open();
    expect(screen.getByText("طالب")).toBeInTheDocument();
    expect(screen.getAllByText("sara@example.com").length).toBeGreaterThan(0);
    expect(screen.getByRole("button", { name: "إضافة صورة" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "إزالة" })).toBeNull();
  });

  it("uploads the chosen image as multipart and then offers removal", async () => {
    await open();
    const file = new File([new Uint8Array([0x89, 0x50, 0x4e, 0x47])], "me.png", { type: "image/png" });
    await userEvent.upload(screen.getByTestId("avatar-input"), file);

    await waitFor(() => expect(fetchMock.mock.calls.some(c => String(c[0]).endsWith("/me/avatar") && c[1]?.method === "PUT")).toBe(true));
    const put = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/me/avatar") && c[1]?.method === "PUT")!;
    expect(put[1].body).toBeInstanceOf(FormData);
    expect(await screen.findByText("تم تحديث صورتك.")).toBeInTheDocument();

    await userEvent.click(await screen.findByRole("button", { name: "إزالة" }));
    await waitFor(() => expect(fetchMock.mock.calls.some(c => c[1]?.method === "DELETE")).toBe(true));
    expect(await screen.findByText("تمت إزالة الصورة.")).toBeInTheDocument();
  });

  it("rejects a non-image file on the client without calling the server", async () => {
    await open();
    const bad = new File(["x"], "doc.pdf", { type: "application/pdf" });
    await userEvent.upload(screen.getByTestId("avatar-input"), bad, { applyAccept: false });
    expect(await screen.findByText(/الصيغة غير مدعومة/)).toBeInTheDocument();
    expect(fetchMock.mock.calls.some(c => String(c[0]).endsWith("/me/avatar"))).toBe(false);
  });

  it("saves the profile data with the chosen city", async () => {
    await open();
    await userEvent.selectOptions(await screen.findByLabelText("المدينة"), "1");
    await userEvent.click(screen.getByRole("button", { name: "حفظ التغييرات" }));
    const call = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/me/profile") && c[1]?.method === "PUT")!;
    expect(JSON.parse(call[1].body)).toEqual({ fullName: "سارة محمد", displayName: "سارة", locale: "ar", cityId: 1 });
  });
});

describe("Avatar privacy in reviews", () => {
  it("lets the user hide their photo from public reviews", async () => {
    const fetchMock = vi.fn();
    vi.stubGlobal("fetch", fetchMock);
    let shown = true;
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      const u = String(url);
      if (u.endsWith("/auth/refresh")) return json(200, { accessToken: "t", expiresAtUtc: "2030-01-01T00:00:00Z", consentRequired: false, user: { id: "u1", displayName: "سارة", roles: ["Student"] } });
      if (u.endsWith("/me/avatar/visibility")) { shown = JSON.parse(String(init?.body)).showInReviews; return json(200, me({ hasAvatar: true, showAvatarInReviews: shown })); }
      if (u.endsWith("/me/profile")) return json(200, me({ hasAvatar: true, showAvatarInReviews: shown }));
      if (u.endsWith("/me/avatar")) return new Response(new Blob(["x"]), { status: 200 });
      return json(200, []);
    });
    render(<MemoryRouter><AuthProvider><ProfilePage /></AuthProvider></MemoryRouter>);
    const box = await screen.findByRole("checkbox", { name: /أظهر صورتي/ });
    expect(box).toBeChecked();
    await userEvent.click(box);
    await waitFor(() => expect(fetchMock.mock.calls.some(c => String(c[0]).endsWith("/me/avatar/visibility"))).toBe(true));
    expect(await screen.findByText("أُخفيت صورتك من تقييماتك.")).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole("checkbox", { name: /أظهر صورتي/ })).not.toBeChecked());
    vi.unstubAllGlobals();
  });
});
