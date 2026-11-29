import { can } from "./auth";
import type { UserSummary } from "./types";

export type AdminBadge = "teachers" | "support" | "finance";
export interface AdminLink { to: string; label: string; badge?: AdminBadge }

/** روابط الإدارة التي تظهر للمستخدم بحسب صلاحياته (مصدر واحد للقائمة الجانبية وقائمة الحساب). */
export function adminLinks(user: UserSummary | null): AdminLink[] {
  const links: AdminLink[] = [];
  if (!user) return links;
  if (can(user, "dashboard.view", "Admin")) links.push({ to: "/admin/dashboard", label: "لوحة الإدارة" });
  if (can(user, "teachers.review", "Admin", "TeacherReviewer")) links.push({ to: "/admin/teachers", label: "مراجعة المدرسين", badge: "teachers" });
  if (can(user, "support.manage", "Support")) links.push({ to: "/admin/support", label: "الدعم الداخلي", badge: "support" });
  else if (user.roles.includes("Admin")) links.push({ to: "/admin/support", label: "النزاعات والاستئنافات", badge: "support" });
  if (can(user, "finance.manage", "Admin", "Finance")) links.push({ to: "/admin/finance", label: "المالية", badge: "finance" });
  if (can(user, "catalog.manage", "Admin")) links.push({ to: "/admin/districts", label: "الكتالوج" });
  if (can(user, "catalog.manage", "Admin")) links.push({ to: "/admin/announcements", label: "الإعلانات" });
  if (can(user, "accounts.support", "Admin", "Support")) links.push({ to: "/admin/users", label: "المستخدمون" });
  if (user.roles.includes("Admin")) links.push({ to: "/admin/roles", label: "الأدوار والصلاحيات" });
  return links;
}
