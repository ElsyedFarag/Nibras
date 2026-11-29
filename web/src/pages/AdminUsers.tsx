import { useEffect, useState } from "react";
import { Link } from "react-router-dom";
import { get, post, put, qs } from "../api";
import { can, useAuth } from "../auth";
import { roleAr, userStatusAr } from "../labels";
import type { AdminUser, AdminUserList } from "../types";
import { Busy, Empty, ErrorNote, Page, StatusPill, useLoad, errorMessage } from "../ui";
import { useFeedback } from "../feedback";
import { FilterChips, Pager, useListQuery } from "../pager";

const PAGE_SIZE = 20;
const STATUSES = ["", "Active", "Unverified", "Suspended"];
const ROLES = ["", "Student", "Parent", "Teacher", "Admin", "Finance", "Support", "TeacherReviewer"];
const roleName = (r: string) => roleAr[r] ?? r; // الأدوار المخصصة تظهر باسمها

interface Act { key: string; label: string; hint: string; path: string; method?: "POST" | "PUT"; manage?: boolean; needsId?: boolean; when: (u: AdminUser) => boolean; done: string }
const CUSTOMER_ROLES = ["Student", "Parent", "Teacher"];
const isStaffUser = (u: AdminUser) => u.roles.some(r => !CUSTOMER_ROLES.includes(r));
const ACTS: Act[] = [
  { key: "unlock", label: "فك القفل", path: "unlock", when: u => !!u.lockedUntilUtc, done: "فُكّ القفل ويمكنه الدخول الآن.", hint: "يُلغي القفل المؤقت بعد المحاولات الفاشلة ليسجّل دخوله فورًا." },
  { key: "reset", label: "إرسال رمز استعادة كلمة المرور", path: "password-reset", when: u => u.isVerified && !u.isSuspended, done: "أُرسل رمز الاستعادة إلى المستخدم.", hint: "يصل الرمز إلى المستخدم نفسه ليعيّن كلمة مرور جديدة من «نسيت كلمة المرور». لا ترى كلمة المرور ولا تعيّنها." },
  { key: "verify", label: "إعادة إرسال رمز التحقق", path: "verification", when: u => !u.isVerified, done: "أُرسل رمز التحقق.", hint: "للحساب الذي لم يصله الرمز أو انتهت صلاحيته." },
  { key: "signout", label: "إخراج من كل الأجهزة", path: "sign-out", when: () => true, done: "أُخرج المستخدم من كل أجهزته.", hint: "عند الشك في اختراق الحساب أو فقدان جهاز." },
  { key: "activate", label: "تفعيل الحساب يدويًا", path: "activation", manage: true, when: u => !u.isVerified, done: "فُعّل الحساب.", hint: "تجاوز التحقق بالرمز. استخدمه فقط بعد التأكد من هوية صاحب الحساب." },
  { key: "contact", label: "تغيير الجوال أو البريد", path: "contact", method: "PUT", manage: true, needsId: true, when: () => true, done: "غُيّرت بيانات الدخول وأُرسل رمز تحقق للجديدة.", hint: "يُخرَج المستخدم من أجهزته ويلزمه التحقق من الوسيلة الجديدة. تأكد من هويته أولًا." }
];

const day = new Intl.DateTimeFormat("ar", { dateStyle: "medium", timeZone: "Asia/Riyadh" });
const statusOf = (u: AdminUser) => (u.isSuspended ? "Suspended" : u.isVerified ? "Active" : "Unverified");

/** يؤخر تحديث البحث في العنوان حتى يتوقف المستخدم عن الكتابة (لا طلب لكل حرف). */
function useDebounced<T>(value: T, ms = 350) {
  const [v, setV] = useState(value);
  useEffect(() => { const t = window.setTimeout(() => setV(value), ms); return () => window.clearTimeout(t); }, [value, ms]);
  return v;
}

function SuspendForm({ user, onCancel, onDone }: { user: AdminUser; onCancel: () => void; onDone: () => void }) {
  const fb = useFeedback();
  const [reason, setReason] = useState("");
  const [busy, setBusy] = useState(false);
  const ok = reason.trim().length >= 5;
  async function submit() {
    setBusy(true);
    try {
      await put(`/admin/users/${user.id}/suspension`, { suspended: true, reason: reason.trim() });
      fb.success("أُوقف الحساب وأُخرج من كل أجهزته.");
      onDone();
    } catch (e) { fb.error(errorMessage(e)); } finally { setBusy(false); }
  }
  return (
    <div className="card suspend-form" role="group" aria-label="إيقاف حساب">
      <h3>إيقاف حساب {user.displayName || user.identifier}</h3>
      <p className="hint">سيُمنع من الدخول فورًا ويُخرج من كل أجهزته، ويختفي من البحث إن كان مدرسًا. السبب يُسجَّل في سجل التدقيق.</p>
      <label>سبب الإيقاف
        <textarea value={reason} maxLength={300} rows={3} onChange={e => setReason(e.target.value)} autoFocus />
      </label>
      <div className="actions">
        <button className="danger" disabled={!ok || busy} onClick={submit}>{busy ? "جارٍ الإيقاف…" : "تأكيد الإيقاف"}</button>
        <button onClick={onCancel} disabled={busy}>تراجع</button>
      </div>
    </div>
  );
}

function ActionForm({ user, acts, onCancel, onDone }: { user: AdminUser; acts: Act[]; onCancel: () => void; onDone: () => void }) {
  const fb = useFeedback();
  const [key, setKey] = useState(acts[0].key);
  const [reason, setReason] = useState("");
  const [identifier, setIdentifier] = useState("");
  const [busy, setBusy] = useState(false);
  const act = acts.find(a => a.key === key) ?? acts[0];
  const ok = reason.trim().length >= 5 && (!act.needsId || identifier.trim().length > 0);
  async function submit() {
    setBusy(true);
    try {
      const body = { reason: reason.trim(), newIdentifier: act.needsId ? identifier.trim() : undefined };
      await (act.method === "PUT" ? put : post)(`/admin/users/${user.id}/${act.path}`, body);
      fb.success(act.done);
      onDone();
    } catch (e) { fb.error(errorMessage(e)); } finally { setBusy(false); }
  }
  return (
    <div className="card suspend-form" role="group" aria-label="إجراء على حساب">
      <h3>مساعدة {user.displayName || user.identifier}</h3>
      <label>الإجراء
        <select value={key} onChange={e => setKey(e.target.value)}>
          {acts.map(a => <option key={a.key} value={a.key}>{a.label}</option>)}
        </select>
      </label>
      <p className="hint">{act.hint} السبب يُسجَّل في سجل التدقيق، ويُنبَّه المستخدم.</p>
      {act.needsId && (
        <label>الجوال أو البريد الجديد
          <input dir="ltr" value={identifier} onChange={e => setIdentifier(e.target.value)} autoComplete="off" placeholder="05xxxxxxxx أو name@example.com" />
        </label>
      )}
      <label>السبب
        <textarea value={reason} maxLength={300} rows={2} onChange={e => setReason(e.target.value)} placeholder="مثال: طلب المستخدم عبر تذكرة رقم …" />
      </label>
      <div className="actions">
        <button className="primary" disabled={!ok || busy} onClick={submit}>{busy ? "جارٍ التنفيذ…" : "تنفيذ"}</button>
        <button onClick={onCancel} disabled={busy}>تراجع</button>
      </div>
    </div>
  );
}

export function AdminUsers() {
  const { user: me } = useAuth();
  const isAdmin = !!me?.roles.includes("Admin");
  const canManage = can(me, "accounts.manage", "Admin");
  const actsFor = (u: AdminUser) => (isStaffUser(u) && !isAdmin ? [] : ACTS.filter(a => (!a.manage || canManage) && a.when(u)));
  const [helping, setHelping] = useState<AdminUser | null>(null);
  const fb = useFeedback();
  const q = useListQuery({ q: "", role: "", status: "" }, { status: STATUSES });
  const [text, setText] = useState(q.values.q);
  const debounced = useDebounced(text);
  useEffect(() => { if (debounced.trim() !== q.values.q) q.update({ q: debounced.trim() }); }, [debounced]); // eslint-disable-line react-hooks/exhaustive-deps

  const { q: search, role, status } = q.values;
  const list = useLoad(() => get<AdminUserList>(`/admin/users${qs({ search, role, status, page: q.page, pageSize: PAGE_SIZE })}`), [search, role, status, q.page]);
  const [target, setTarget] = useState<AdminUser | null>(null);
  const c = list.data?.counts;
  const rows = list.data?.page.items ?? [];

  async function reinstate(u: AdminUser) {
    if (!(await fb.confirm({ title: `إعادة تفعيل ${u.displayName || u.identifier}؟`, message: "سيتمكن من تسجيل الدخول من جديد.", confirmText: "إعادة التفعيل" }))) return;
    try { await put(`/admin/users/${u.id}/suspension`, { suspended: false }); fb.success("أُعيد تفعيل الحساب."); list.reload(); }
    catch (e) { fb.error(errorMessage(e)); }
  }

  const stat = (label: string, n: number | undefined, value: string) => (
    <button type="button" className={status === value ? "stat on" : "stat"} onClick={() => q.update({ status: value })} aria-pressed={status === value}>
      <strong>{n ?? "–"}</strong><span>{label}</span>
    </button>
  );

  return (
    <Page title="المستخدمون" lead="ابحث عن أي حساب وساعد صاحبه: فك القفل، رمز الاستعادة، التحقق، الإخراج من الأجهزة. الأدوار تُدار من صفحة الأدوار.">
      <div className="user-stats">
        {stat("الكل", c?.total, "")}{stat("نشط", c?.active, "Active")}{stat("غير مفعّل", c?.unverified, "Unverified")}{stat("موقوف", c?.suspended, "Suspended")}
        <Link className="stat link-stat" to="/admin/roles"><strong>{c?.staff ?? "–"}</strong><span>موظفو الإدارة ←</span></Link>
      </div>

      <div className="inline-filters">
        <label>بحث بالاسم أو الجوال أو البريد
          <input type="search" value={text} onChange={e => setText(e.target.value)} placeholder="مثال: 0512345678" autoComplete="off" />
        </label>
        <label>الدور
          <select value={role} onChange={e => q.update({ role: e.target.value })}>
            {ROLES.map(r => <option key={r} value={r}>{r ? roleName(r) : "كل الأدوار"}</option>)}
            {role && !ROLES.includes(role) && <option value={role}>{role}</option>}
          </select>
        </label>
      </div>
      <FilterChips label="الحالة" value={status} onChange={v => q.update({ status: v })}
        options={STATUSES.map(s => ({ value: s, label: s ? userStatusAr[s] : "الكل" }))} />

      <ErrorNote error={list.error} />
      {helping && <ActionForm user={helping} acts={actsFor(helping)} onCancel={() => setHelping(null)} onDone={() => { setHelping(null); list.reload(); }} />}
      {target && <SuspendForm user={target} onCancel={() => setTarget(null)} onDone={() => { setTarget(null); list.reload(); }} />}
      <Busy load={list} />

      {list.data && rows.length === 0 && <Empty>لا يوجد مستخدمون بهذه المرشحات.</Empty>}
      {rows.length > 0 && (
        <div className="table-wrap">
          <table>
            <thead><tr><th>المستخدم</th><th>الأدوار</th><th>الحالة</th><th>أمان</th><th>انضمّ</th><th></th></tr></thead>
            <tbody>
              {rows.map(u => {
                const st = statusOf(u);
                return (
                  <tr key={u.id}>
                    <td><div><strong>{u.displayName || "—"}</strong><br /><bdi dir="ltr" className="muted">{u.identifier}</bdi></div></td>
                    <td><div>{u.roles.length ? u.roles.map(r => <span key={r} className="rolechip">{roleName(r)}</span>) : "—"}</div></td>
                    <td><div><StatusPill tone={st === "Active" ? "ok" : st === "Suspended" ? "bad" : "warn"}>{userStatusAr[st]}</StatusPill>{u.lockedUntilUtc && <> <StatusPill tone="warn">مقفل مؤقتًا</StatusPill></>}</div></td>
                    <td>{u.twoFactorEnabled ? <StatusPill tone="ok">مصادقة ثنائية</StatusPill> : <span className="muted">—</span>}</td>
                    <td>{day.format(new Date(u.createdAtUtc))}</td>
                    <td className="row-actions">
                      {actsFor(u).length > 0 && <button className="sm" onClick={() => { setTarget(null); setHelping(u); }}>مساعدة</button>}
                      {isAdmin && (u.isSuspended
                        ? <button className="sm" onClick={() => reinstate(u)}>إعادة التفعيل</button>
                        : <button className="sm danger" onClick={() => { setHelping(null); setTarget(u); }}>إيقاف</button>)}
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}
      <Pager data={list.data?.page} page={q.page} onPage={p => q.update({ page: p })} pageSize={PAGE_SIZE} />
    </Page>
  );
}

export default AdminUsers;
