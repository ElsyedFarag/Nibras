import { useState, type FormEvent } from "react";
import { del, get, post, put, qs } from "../api";
import type { CreatedStaff, CustomRole, PermissionInfo, StaffUser } from "../types";
import { Busy, Empty, ErrorNote, Page, useLoad } from "../ui";
import { useFeedback } from "../feedback";

/** إنشاء دور مخصص وتحديد صلاحياته (FR-ADM-09). المدير الثابت فقط. */
function RolesTab() {
  const fb = useFeedback();
  const perms = useLoad(() => get<PermissionInfo[]>("/admin/rbac/permissions"), []);
  const roles = useLoad(() => get<CustomRole[]>("/admin/rbac/roles"), []);
  const [name, setName] = useState("");
  const [picked, setPicked] = useState<string[]>([]);
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);

  const toggle = (code: string) => setPicked(p => (p.includes(code) ? p.filter(x => x !== code) : [...p, code]));
  const edit = (r: CustomRole) => { setName(r.name); setPicked(r.permissions); };

  async function save(e: FormEvent) {
    e.preventDefault(); setError(null); setBusy(true);
    try { await put("/admin/rbac/roles", { name: name.trim(), permissions: picked }); fb.success("حُفظ الدور وصلاحياته."); setName(""); setPicked([]); roles.reload(); }
    catch (err) { setError(err); } finally { setBusy(false); }
  }
  async function remove(r: CustomRole) {
    setError(null);
    if (!(await fb.confirm({ title: `حذف دور «${r.name}»؟`, message: "سيفقد من يحمل هذا الدور صلاحياته فورًا.", confirmText: "حذف الدور", tone: "danger" }))) return;
    try { await del(`/admin/rbac/roles/${encodeURIComponent(r.name)}`); fb.success("حُذف الدور."); roles.reload(); }
    catch (err) { setError(err); }
  }
  const label = (code: string) => perms.data?.find(p => p.code === code)?.descriptionAr ?? code;

  return (
    <section>
      <ErrorNote error={perms.error ?? roles.error ?? error} />
      <Busy load={roles} />
      <form onSubmit={save} className="card">
        <h2>دور جديد أو تعديل دور</h2>
        <label>اسم الدور<input value={name} maxLength={60} onChange={e => setName(e.target.value)} required /></label>
        <fieldset>
          <legend>الصلاحيات</legend>
          {perms.data?.map(p => (
            <label key={p.code} className="row">
              <input type="checkbox" checked={picked.includes(p.code)} onChange={() => toggle(p.code)} /> {p.descriptionAr}
            </label>
          ))}
        </fieldset>
        <p className="hint">تغيير صلاحيات دور قائم ينهي جلسات أعضائه فيعيدون الدخول. المصادقة الثنائية اختيارية لحسابات الإدارة، ويُنصح بتفعيلها.</p>
        <button className="primary" disabled={busy || !name.trim() || picked.length === 0}>حفظ الدور</button>
      </form>

      {roles.data && roles.data.length === 0 && <Empty>لا أدوار مخصصة بعد.</Empty>}
      <ul className="cards">
        {roles.data?.map(r => (
          <li key={r.name} className="card">
            <h2>{r.name}</h2>
            <p className="meta">{r.memberCount} مستخدم</p>
            <ul>{r.permissions.map(c => <li key={c}>{label(c)}</li>)}</ul>
            <div className="actions">
              <button onClick={() => edit(r)}>تعديل</button>
              <button onClick={() => remove(r)} disabled={r.memberCount > 0} title={r.memberCount > 0 ? "الدور مُسنَد لمستخدمين" : undefined}>حذف</button>
            </div>
          </li>
        ))}
      </ul>
    </section>
  );
}

/** إسناد الأدوار المخصصة لمستخدم موجود بمعرّفه (بريد أو جوال بصيغة التسجيل). */
function UsersTab() {
  const fb = useFeedback();
  const roles = useLoad(() => get<CustomRole[]>("/admin/rbac/roles"), []);
  const [identifier, setIdentifier] = useState("");
  const [user, setUser] = useState<StaffUser | null>(null);
  const [picked, setPicked] = useState<string[]>([]);
  const [error, setError] = useState<unknown>(null);
  const [saved, setSaved] = useState(false);

  async function find(e: FormEvent) {
    e.preventDefault(); setError(null); setSaved(false); setUser(null);
    try { const u = await get<StaffUser>(`/admin/rbac/users${qs({ identifier: identifier.trim() })}`); setUser(u); setPicked(u.customRoles); }
    catch (err) { setError(err); }
  }
  async function save() {
    if (!user) return;
    setError(null); setSaved(false);
    try { const u = await put<StaffUser>(`/admin/rbac/users/${user.userId}/roles`, { roles: picked }); setUser(u); setPicked(u.customRoles); setSaved(true); fb.success("حُفظت أدوار المستخدم."); }
    catch (err) { setError(err); }
  }
  const toggle = (n: string) => setPicked(p => (p.includes(n) ? p.filter(x => x !== n) : [...p, n]));
  async function resetTwoFactor() {
    if (!user) return;
    if (!(await fb.confirm({ title: "إعادة ضبط المصادقة الثنائية؟", message: "سيُطلب من المستخدم تفعيلها من جديد عند دخوله.", confirmText: "إعادة الضبط", tone: "warning" }))) return;
    setError(null); setSaved(false);
    try { setUser(await post<StaffUser>(`/admin/rbac/users/${user.userId}/reset-two-factor`)); fb.success("أُعيد ضبط المصادقة الثنائية للمستخدم."); }
    catch (err) { setError(err); }
  }

  return (
    <section>
      <form onSubmit={find} className="row">
        <label>معرّف المستخدم<input value={identifier} onChange={e => setIdentifier(e.target.value)} placeholder="بريد أو +966…" required /></label>
        <button className="primary">بحث</button>
      </form>
      <ErrorNote error={roles.error ?? error} />
      {user && (
        <div className="card">
          <h2>{user.displayName || user.identifier}</h2>
          <p className="meta">{user.identifier} — أدوار ثابتة: {user.builtInRoles.join("، ") || "—"}</p>
          {!user.twoFactorEnabled && <p className="hint">المصادقة الثنائية غير مفعّلة (اختيارية؛ تُعرض عليه دعوة لتفعيلها عند دخوله).</p>}
          {roles.data && roles.data.length === 0 && <Empty>أنشئ دورًا مخصصًا أولًا من تبويب الأدوار.</Empty>}
          {roles.data?.map(r => (
            <label key={r.name} className="row"><input type="checkbox" checked={picked.includes(r.name)} onChange={() => toggle(r.name)} /> {r.name}</label>
          ))}
          <div className="actions">
            <button className="primary" onClick={save}>حفظ الإسناد</button>
            {user.twoFactorEnabled && <button onClick={resetTwoFactor}>إعادة تعيين المصادقة الثنائية</button>}
          </div>
          {saved && <p className="hint">تم الحفظ، وأُنهيت جلساته ليعيد الدخول.</p>}
        </div>
      )}
    </section>
  );
}

const builtInStaff: { code: string; label: string }[] = [
  { code: "Support", label: "الدعم" }, { code: "TeacherReviewer", label: "مراجعة المدرسين" }, { code: "Finance", label: "المالية" }
];

/** إنشاء حساب موظف: تُولَّد كلمة مرور مؤقتة تظهر مرة واحدة، وتُعرض على الموظف دعوة لتفعيل المصادقة الثنائية (اختيارية) عند أول دخول. */
function NewStaffTab() {
  const fb = useFeedback();
  const roles = useLoad(() => get<CustomRole[]>("/admin/rbac/roles"), []);
  const [identifier, setIdentifier] = useState("");
  const [fullName, setFullName] = useState("");
  const [picked, setPicked] = useState<string[]>([]);
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);
  const [created, setCreated] = useState<CreatedStaff | null>(null);
  const toggle = (n: string) => setPicked(p => (p.includes(n) ? p.filter(x => x !== n) : [...p, n]));

  async function submit(e: FormEvent) {
    e.preventDefault(); setError(null); setCreated(null); setBusy(true);
    try {
      setCreated(await post<CreatedStaff>("/admin/rbac/users", { identifier: identifier.trim(), fullName: fullName.trim(), roles: picked }));
      setIdentifier(""); setFullName(""); setPicked([]);
      fb.success("أُنشئ حساب الموظف. انسخ كلمة المرور المؤقتة الآن، فلن تظهر مرة أخرى.");
    } catch (err) { setError(err); } finally { setBusy(false); }
  }
  return (
    <section>
      <form onSubmit={submit} className="form card">
        <h2>موظف جديد</h2>
        <label>الاسم الكامل<input value={fullName} onChange={e => setFullName(e.target.value)} required /></label>
        <label>البريد الإلكتروني أو الجوال<input dir="ltr" value={identifier} onChange={e => setIdentifier(e.target.value)} required /></label>
        <fieldset>
          <legend>الأدوار</legend>
          {builtInStaff.map(r => (
            <label key={r.code} className="row"><input type="checkbox" checked={picked.includes(r.code)} onChange={() => toggle(r.code)} /> {r.label}</label>
          ))}
          {roles.data?.map(r => (
            <label key={r.name} className="row"><input type="checkbox" checked={picked.includes(r.name)} onChange={() => toggle(r.name)} /> {r.name}</label>
          ))}
        </fieldset>
        <ErrorNote error={roles.error ?? error} />
        <button className="primary" disabled={busy || picked.length === 0}>{busy ? "جارٍ الإنشاء…" : "إنشاء الحساب"}</button>
      </form>
      {created && (
        <div className="notice" role="status">
          <p>تم إنشاء حساب {created.user.displayName || created.user.identifier}. كلمة المرور المؤقتة تظهر الآن مرة واحدة فقط:</p>
          <p><strong dir="ltr">{created.temporaryPassword}</strong></p>
          <p className="hint">أرسلها للموظف بقناة آمنة. تُعرض عليه عند أول دخول دعوة لتفعيل المصادقة الثنائية (اختيارية)، ويستعيد كلمة مرور جديدة من «نسيت كلمة المرور».</p>
        </div>
      )}
    </section>
  );
}

export function AdminRoles() {
  const [tab, setTab] = useState<"roles" | "users" | "staff">("roles");
  return (
    <Page title="الأدوار والصلاحيات" lead="حسابات الموظفين وصلاحياتهم، وسجل التدقيق.">
      <div className="tabs">
        <button className={tab === "roles" ? "primary" : ""} onClick={() => setTab("roles")}>الأدوار</button>
        <button className={tab === "users" ? "primary" : ""} onClick={() => setTab("users")}>إسناد للمستخدمين</button>
        <button className={tab === "staff" ? "primary" : ""} onClick={() => setTab("staff")}>موظف جديد</button>
      </div>
      {tab === "roles" ? <RolesTab /> : tab === "users" ? <UsersTab /> : <NewStaffTab />}
    </Page>
  );
}
