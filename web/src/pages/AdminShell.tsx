import { useEffect, useRef, type ReactElement } from "react";
import { NavLink, Outlet } from "react-router-dom";
import { adminLinks, type AdminBadge } from "../adminNav";
import { get } from "../api";
import { can, useAuth } from "../auth";
import type { Dashboard } from "../types";
import { useLoad } from "../ui";

/** عدّادات "يحتاج متابعة" على القائمة الجانبية؛ تُحسب من لوحة الإدارة وتتحدث لحظيًا. */
export function badgeCounts(d: Dashboard | null | undefined): Record<AdminBadge, number> {
  if (!d) return { teachers: 0, support: 0, finance: 0 };
  return {
    teachers: d.teacherReviewQueue.pending,
    support: d.openDisputes + (d.pendingAppeals ?? 0) + d.tickets.unassigned,
    finance: d.payments.refundsPendingApproval + d.payments.needsReview + d.payments.refundsFailed
  };
}

function Counts({ children }: { children: (c: Record<AdminBadge, number>) => ReactElement }) {
  const d = useLoad(() => get<Dashboard>("/admin/dashboard"), [], { live: ["admin"] });
  return children(badgeCounts(d.data));
}

function Nav({ counts }: { counts: Record<AdminBadge, number> }) {
  const { user } = useAuth();
  const links = adminLinks(user);
  return (
    <nav className="admin-nav" aria-label="أقسام الإدارة">
      {links.map(l => {
        const n = l.badge ? counts[l.badge] : 0;
        return (
          <NavLink key={l.to} to={l.to} className={({ isActive }) => (isActive ? "on" : undefined)}>
            <span>{l.label}</span>
            {n > 0 && <b className="count" aria-label={`${n} بحاجة إلى متابعة`}>{n > 99 ? "99+" : n}</b>}
          </NavLink>
        );
      })}
    </nav>
  );
}

/** يكتب عنوان كل عمود في خلايا الجدول (data-label) ليتحول الجدول على الجوال إلى بطاقات مقروءة بدل تمرير أفقي. */
export function labelTableCells(root: ParentNode) {
  root.querySelectorAll("table").forEach(table => {
    const heads = Array.from(table.querySelectorAll("thead th")).map(th => th.textContent?.trim() ?? "");
    if (heads.length === 0) return;
    table.querySelectorAll("tbody tr").forEach(tr => {
      Array.from(tr.children).forEach((td, i) => {
        const label = heads[i] ?? "";
        if (label && td.getAttribute("data-label") !== label) td.setAttribute("data-label", label);
      });
    });
  });
}

/** هيكل موحّد لصفحات الإدارة: قائمة جانبية على الشاشات الكبيرة، وشريط أفقي قابل للتمرير على الجوال. */
export function AdminShell() {
  const { user } = useAuth();
  const withCounts = can(user, "dashboard.view", "Admin");
  const body = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const el = body.current;
    if (!el) return;
    labelTableCells(el);
    const watch = new MutationObserver(() => labelTableCells(el)); // الجداول تُرسم بعد وصول البيانات
    watch.observe(el, { childList: true, subtree: true });
    return () => watch.disconnect();
  }, []);
  return (
    <div className="admin-shell">
      <aside>{withCounts ? <Counts>{c => <Nav counts={c} />}</Counts> : <Nav counts={{ teachers: 0, support: 0, finance: 0 }} />}</aside>
      <div className="admin-body" ref={body}><Outlet /></div>
    </div>
  );
}
