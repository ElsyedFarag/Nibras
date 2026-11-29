import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AdminRoles } from "../pages/AdminRoles";
import { can } from "../auth";

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const perms = [
  { code: "audit.view", descriptionAr: "عرض سجل التدقيق" },
  { code: "support.manage", descriptionAr: "الدعم" }
];

describe("Admin roles", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  it("saves a role with the chosen permissions", async () => {
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (init?.method === "PUT") return json(200, { name: "مدقق", permissions: ["audit.view"], memberCount: 0 });
      if (url.includes("/rbac/permissions")) return json(200, perms);
      return json(200, []);
    });
    render(<AdminRoles />);
    await userEvent.type(await screen.findByLabelText("اسم الدور"), "مدقق");
    const save = screen.getByRole("button", { name: "حفظ الدور" });
    expect(save).toBeDisabled();
    await userEvent.click(await screen.findByLabelText("عرض سجل التدقيق"));
    await userEvent.click(save);
    const call = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/admin/rbac/roles") && c[1]?.method === "PUT");
    expect(JSON.parse(call![1].body)).toEqual({ name: "مدقق", permissions: ["audit.view"] });
  });

  it("assigns custom roles to a found user", async () => {
    const user = { userId: "u1", identifier: "+966500000000", displayName: "سارة", isSuspended: false, twoFactorEnabled: false, builtInRoles: ["Student"], customRoles: [] };
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (init?.method === "PUT") return json(200, { ...user, customRoles: ["مدقق"] });
      if (url.includes("/rbac/users")) return json(200, user);
      if (url.includes("/rbac/roles")) return json(200, [{ name: "مدقق", permissions: ["audit.view"], memberCount: 0 }]);
      return json(200, perms);
    });
    render(<AdminRoles />);
    await userEvent.click(await screen.findByRole("button", { name: "إسناد للمستخدمين" }));
    await userEvent.type(screen.getByLabelText("معرّف المستخدم"), "+966500000000");
    await userEvent.click(screen.getByRole("button", { name: "بحث" }));
    await userEvent.click(await screen.findByLabelText("مدقق"));
    await userEvent.click(screen.getByRole("button", { name: "حفظ الإسناد" }));
    const call = fetchMock.mock.calls.find(c => String(c[0]).endsWith("/admin/rbac/users/u1/roles") && c[1]?.method === "PUT");
    expect(JSON.parse(call![1].body)).toEqual({ roles: ["مدقق"] });
  });
});

describe("New staff", () => {
  const fetchMock = vi.fn();
  beforeEach(() => { vi.stubGlobal("fetch", fetchMock); fetchMock.mockReset(); });
  afterEach(() => vi.unstubAllGlobals());

  it("creates a staff account and shows the temporary password once", async () => {
    const user = { userId: "u9", identifier: "new@example.sa", displayName: "موظف", isSuspended: false, twoFactorEnabled: false, builtInRoles: ["Support"], customRoles: [] };
    fetchMock.mockImplementation(async (_url: string, init?: RequestInit) =>
      init?.method === "POST" ? json(201, { user, temporaryPassword: "Tmp-Pass-1234567x" }) : json(200, []));
    render(<AdminRoles />);
    await userEvent.click(await screen.findByRole("button", { name: "موظف جديد" }));
    const submit = screen.getByRole("button", { name: "إنشاء الحساب" });
    expect(submit).toBeDisabled();
    await userEvent.type(screen.getByLabelText("الاسم الكامل"), "موظف جديد");
    await userEvent.type(screen.getByLabelText("البريد الإلكتروني أو الجوال"), " new@example.sa ");
    await userEvent.click(screen.getByLabelText("الدعم"));
    await userEvent.click(submit);
    expect(await screen.findByText("Tmp-Pass-1234567x")).toBeInTheDocument();
    const call = fetchMock.mock.calls.find(c => c[1]?.method === "POST");
    expect(JSON.parse(call![1].body)).toEqual({ identifier: "new@example.sa", fullName: "موظف جديد", roles: ["Support"] });
  });
});

describe("can()", () => {
  const u = (roles: string[], permissions?: string[]) => ({ id: "1", displayName: "x", roles: roles as never, permissions });
  it("accepts a fixed role or a custom-role permission, nothing else", () => {
    expect(can(u(["Admin"]), "audit.view", "Admin")).toBe(true);
    expect(can(u(["Student", "مدقق"], ["audit.view"]), "audit.view", "Admin")).toBe(true);
    expect(can(u(["Student"], ["support.manage"]), "audit.view", "Admin")).toBe(false);
    expect(can(null, "audit.view", "Admin")).toBe(false);
  });
});
