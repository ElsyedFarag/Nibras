import { describe, expect, it } from "vitest";
import { adminLinks } from "../adminNav";
import { badgeCounts, labelTableCells } from "../pages/AdminShell";
import type { Dashboard, UserSummary } from "../types";

const user = (roles: UserSummary["roles"], permissions?: string[]): UserSummary => ({ id: "u", displayName: "x", roles, permissions });

describe("adminLinks", () => {
  it("gives a full admin every section", () => {
    const to = adminLinks(user(["Admin"])).map(l => l.to);
    expect(to).toEqual(expect.arrayContaining(["/admin/dashboard", "/admin/teachers", "/admin/support", "/admin/finance", "/admin/districts", "/admin/announcements", "/admin/roles", "/admin/users"]));
  });
  it("gives support the tickets and the users page but not roles", () => {
    expect(adminLinks(user(["Support"])).map(l => l.to)).toEqual(["/admin/support", "/admin/users"]);
  });
  it("gives a reviewer only the review queue", () => {
    expect(adminLinks(user(["TeacherReviewer"])).map(l => l.to)).toEqual(["/admin/teachers"]);
  });
  it("gives finance staff only finance", () => {
    expect(adminLinks(user(["Finance"])).map(l => l.to)).toEqual(["/admin/finance"]);
  });
  it("gives nothing to anonymous or customers", () => {
    expect(adminLinks(null)).toEqual([]);
    expect(adminLinks(user(["Student"]))).toEqual([]);
  });
});

describe("badgeCounts", () => {
  it("sums what needs attention per section", () => {
    const d = { teacherReviewQueue: { pending: 3 }, openDisputes: 2, pendingAppeals: 1, tickets: { unassigned: 4 }, payments: { refundsPendingApproval: 1, needsReview: 2, refundsFailed: 1 } } as unknown as Dashboard;
    expect(badgeCounts(d)).toEqual({ teachers: 3, support: 7, finance: 4 });
    expect(badgeCounts(null)).toEqual({ teachers: 0, support: 0, finance: 0 });
  });
});

describe("labelTableCells", () => {
  it("copies column titles onto cells so tables can stack as cards on phones", () => {
    const root = document.createElement("div");
    root.innerHTML = "<table><thead><tr><th>المستخدم</th><th>الحالة</th><th></th></tr></thead><tbody><tr><td>سارة</td><td>نشط</td><td><button>x</button></td></tr></tbody></table>";
    labelTableCells(root);
    const cells = Array.from(root.querySelectorAll("td")).map(td => td.getAttribute("data-label"));
    expect(cells).toEqual(["المستخدم", "الحالة", null]);
  });
});
