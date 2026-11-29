import { useState, type ReactNode } from "react";
import { Link, useInRouterContext } from "react-router-dom";
import { can, useAuth } from "../auth";
import { get, qs } from "../api";
import { formatWhen } from "../labels";
import type { AuditLog, Dashboard, Paged } from "../types";
import { AdminAnalytics } from "./AdminAnalytics";
import { Empty, ErrorNote, Page, useLoad, Busy } from "../ui";
import { Pager } from "../pager";

const AUDIT_PAGE_SIZE = 25;

/** رابط داخلي إن وُجد Router (الاختبارات المعزولة تعرض نصًا عاديًا). */
function Go({ to, children }: { to?: string; children: ReactNode }) {
  const inRouter = useInRouterContext();
  return to && inRouter ? <Link className="kpi-link" to={to}>{children}</Link> : <>{children}</>;
}

function Kpi({ label, value, warn, to }: { label: string; value: number; warn?: boolean; to?: string }) {
  const hot = !!warn && value > 0;
  return (
    <li className={hot ? "card kpi hot" : "card kpi"}>
      <strong>{value}</strong>
      <p className="meta"><Go to={to}>{label}</Go></p>
    </li>
  );
}

function Kpis() {
  const d = useLoad(() => get<Dashboard>("/admin/dashboard"), [], { live: ["admin"] });
  const x = d.data;
  const attention = x ? x.teacherReviewQueue.pending + x.openDisputes + (x.pendingAppeals ?? 0) + x.tickets.unassigned + x.tickets.urgent + x.tickets.awaitingFirstResponse + x.payments.failedLast24h + x.payments.needsReview + x.payments.refundsPendingApproval + x.payments.refundsFailed : 0;
  return (
    <section>
      <ErrorNote error={d.error} /><Busy load={d} />
      {x && (
        <>
          <p className={attention > 0 ? "notice bad" : "notice ok"} role="status">
            {attention > 0 ? `${attention} بند يحتاج متابعتك الآن.` : "لا شيء يحتاج متابعة الآن."}
          </p>
          <h2>حجوزات اليوم ({x.todayRiyadh})</h2>
          <ul className="cards grid">
            <Kpi label="الإجمالي" value={x.bookingsToday.total} />
            <Kpi label="بانتظار المدرس" value={x.bookingsToday.awaitingTeacher} />
            <Kpi label="بانتظار الدفع" value={x.bookingsToday.awaitingPayment} />
            <Kpi label="مؤكدة" value={x.bookingsToday.confirmed} />
            <Kpi label="جارية" value={x.bookingsToday.inProgress} />
          </ul>
          <h2>يحتاج متابعة</h2>
          <ul className="cards grid">
            <Kpi label="مدرسون بانتظار المراجعة" value={x.teacherReviewQueue.pending} warn to="/admin/teachers" />
            <Kpi label="نزاعات مفتوحة" value={x.openDisputes} warn to="/admin/support?tab=disputes" />
            <Kpi label="استئنافات بانتظار المراجعة" value={x.pendingAppeals ?? 0} warn to="/admin/support?tab=disputes" />
            <Kpi label="تذاكر مفتوحة" value={x.tickets.open} to="/admin/support?tab=tickets" />
            <Kpi label="تذاكر بلا مسؤول" value={x.tickets.unassigned} warn to="/admin/support?tab=tickets" />
            <Kpi label="تذاكر عاجلة" value={x.tickets.urgent} warn to="/admin/support?tab=tickets" />
            <Kpi label="تنتظر أول رد" value={x.tickets.awaitingFirstResponse} warn to="/admin/support?tab=tickets" />
            <Kpi label="دفعات فاشلة (24 ساعة)" value={x.payments.failedLast24h} warn to="/admin/finance" />
            <Kpi label="دفعات تحتاج مراجعة" value={x.payments.needsReview} warn to="/admin/finance" />
            <Kpi label="استردادات بانتظار الاعتماد" value={x.payments.refundsPendingApproval} warn to="/admin/finance?tab=refunds" />
            <Kpi label="استردادات فاشلة" value={x.payments.refundsFailed} warn to="/admin/finance?tab=refunds" />
          </ul>
          <p className="hint">حُسبت عند {formatWhen(x.generatedAtUtc)}.</p>
        </>
      )}
    </section>
  );
}

function Audit() {
  const [action, setAction] = useState("");
  const [entityType, setEntityType] = useState("");
  const [applied, setApplied] = useState({ action: "", entityType: "" });
  const [page, setPage] = useState(1);
  const list = useLoad(() => get<Paged<AuditLog>>(`/admin/audit-logs${qs({ action: applied.action || undefined, entityType: applied.entityType || undefined, pageSize: AUDIT_PAGE_SIZE, page })}`), [applied, page]);
  return (
    <section>
      <h2>سجل التدقيق</h2>
      <form className="form cols" onSubmit={e => { e.preventDefault(); setApplied({ action: action.trim(), entityType: entityType.trim() }); setPage(1); }}>
        <label>الإجراء (مثل booking.confirmed)<input dir="ltr" value={action} onChange={e => setAction(e.target.value)} /></label>
        <label>نوع الكيان (مثل Booking)<input dir="ltr" value={entityType} onChange={e => setEntityType(e.target.value)} /></label>
        <button className="primary">بحث</button>
      </form>
      <ErrorNote error={list.error} /><Busy load={list} />
      {list.data && list.data.items.length === 0 && <Empty>لا نتائج.</Empty>}
      {list.data && list.data.items.length > 0 && (
        <div className="table-wrap">
          <table>
            <thead><tr><th>الوقت</th><th>الإجراء</th><th>الكيان</th><th>المعرّف</th></tr></thead>
            <tbody>
              {list.data.items.map(a => (
                <tr key={a.id}>
                  <td>{formatWhen(a.createdAtUtc)}</td>
                  <td dir="ltr">{a.action}</td>
                  <td>{a.entityType}</td>
                  <td dir="ltr" className="meta">{a.entityId}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      <Pager data={list.data} page={page} pageSize={AUDIT_PAGE_SIZE} onPage={setPage} />
      <p className="hint">السجل للقراءة فقط ولا يمكن تعديله.</p>
    </section>
  );
}

export function AdminDashboard() {
  const { user } = useAuth();
  return (
    <Page title="لوحة الإدارة" lead="نظرة سريعة على حجوزات اليوم وما يحتاج متابعتك.">
      <Kpis />
      <AdminAnalytics />
      {can(user, "audit.view", "Admin") && <Audit />}
    </Page>
  );
}
