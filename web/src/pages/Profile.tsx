import { useEffect, useRef, useState, type ChangeEvent, type FormEvent } from "react";
import { Link } from "react-router-dom";
import { api, del, get, post, put } from "../api";
import { OtpInput } from "../otp";
import { BirthDateField, GenderField, personalBody } from "../personal";
import { MyAvatar, setMyAvatar } from "../avatar";
import { useAuth, isCustomer } from "../auth";
import type { City, Profile } from "../types";
import { ErrorNote, Page, useLoad, Busy, StatusPill } from "../ui";
import { useFeedback } from "../feedback";

const roleAr: Record<string, string> = {
  Student: "طالب", Parent: "ولي أمر", Teacher: "مدرس", Admin: "مدير النظام", Support: "الدعم", Finance: "المالية"
};
const MAX_BYTES = 2 * 1024 * 1024;
const ACCEPT = ["image/jpeg", "image/png"];

/** يصغّر الصورة ويقصّها مربعة (حتى 512px) قبل الرفع لتسريع الرفع وتوحيد الشكل. عند تعذّر ذلك تُرفع كما هي. */
async function prepare(file: File): Promise<Blob> {
  try {
    const bmp = await createImageBitmap(file);
    const side = Math.min(bmp.width, bmp.height);
    const out = Math.min(512, side);
    const canvas = document.createElement("canvas");
    canvas.width = out; canvas.height = out;
    const ctx = canvas.getContext("2d");
    if (!ctx) return file;
    ctx.drawImage(bmp, (bmp.width - side) / 2, (bmp.height - side) / 2, side, side, 0, 0, out, out);
    const blob = await new Promise<Blob | null>(r => canvas.toBlob(r, "image/jpeg", 0.88));
    return blob && blob.size > 0 && blob.size < file.size ? blob : file;
  } catch { return file; }
}

function AvatarEditor({ profile, onChange }: { profile: Profile; onChange: () => void }) {
  const { user } = useAuth();
  const input = useRef<HTMLInputElement>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const [localError, setLocalError] = useState("");
  const [note, setNote] = useState("");
  const fb = useFeedback();

  async function pick(e: ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0];
    e.target.value = "";
    setLocalError(""); setNote(""); setError(null);
    if (!file || !user) return;
    if (!ACCEPT.includes(file.type)) { setLocalError("الصيغة غير مدعومة. اختر صورة JPG أو PNG."); return; }
    setBusy(true);
    try {
      const blob = await prepare(file);
      if (blob.size > MAX_BYTES) { setLocalError("حجم الصورة يتجاوز 2 ميغابايت."); return; }
      const fd = new FormData();
      fd.append("file", blob, "avatar");
      await api("PUT", "/me/avatar", fd);
      setMyAvatar(user.id, blob);
      setNote("تم تحديث صورتك.");
      onChange();
    } catch (err) { setError(err); } finally { setBusy(false); }
  }

  async function toggleReviews(e: ChangeEvent<HTMLInputElement>) {
    const show = e.target.checked;
    setBusy(true); setError(null); setLocalError(""); setNote("");
    try {
      await put("/me/avatar/visibility", { showInReviews: show });
      setNote(show ? "ستظهر صورتك بجانب تقييماتك." : "أُخفيت صورتك من تقييماتك.");
      onChange();
    } catch (err) { setError(err); } finally { setBusy(false); }
  }

  async function remove() {
    if (!user) return;
    const yes = await fb.confirm({ title: "إزالة صورتك؟", message: "ستظهر الحروف الأولى من اسمك بدل الصورة.", tone: "warning", confirmText: "نعم، أزلها", cancelText: "تراجع" });
    if (!yes) return;
    setBusy(true); setError(null); setLocalError(""); setNote("");
    try {
      await api("DELETE", "/me/avatar");
      setMyAvatar(user.id, null);
      setNote("تمت إزالة الصورة.");
      onChange();
    } catch (err) { setError(err); } finally { setBusy(false); }
  }

  return (
    <div className="avatar-editor">
      <button type="button" className="avatar-pick" onClick={() => input.current?.click()} disabled={busy} aria-label="تغيير الصورة">
        <MyAvatar className="xl" />
        <span className="avatar-cam" aria-hidden="true">{busy ? "…" : "📷"}</span>
      </button>
      <input ref={input} type="file" accept="image/jpeg,image/png" hidden onChange={pick} aria-label="اختيار صورة" data-testid="avatar-input" />
      <div className="avatar-actions">
        <button type="button" onClick={() => input.current?.click()} disabled={busy}>{profile.hasAvatar ? "تغيير الصورة" : "إضافة صورة"}</button>
        {profile.hasAvatar && <button type="button" className="link" onClick={remove} disabled={busy}>إزالة</button>}
      </div>
      <p className="hint">JPG أو PNG حتى 2 ميغابايت. تُقصّ الصورة مربعة تلقائيًا.</p>
      {profile.hasAvatar && (
        <label className="check avatar-privacy">
          <input type="checkbox" checked={profile.showAvatarInReviews !== false} disabled={busy} onChange={toggleReviews} />
          أظهر صورتي بجانب تقييماتي للمدرسين
        </label>
      )}
      {localError && <div role="alert" className="error"><p>{localError}</p></div>}
      <ErrorNote error={error} />
      {note && <p role="status" className="hint ok">{note}</p>}
    </div>
  );
}

/** وسائل التواصل: الأساسية (للدخول) وثانوية يضيفها المستخدم ويوثّقها برمز (جوال لمن سجّل ببريد، وبريد لمن سجّل بجوال). */
export function ContactsCard({ profile, onChange }: { profile: Profile; onChange: () => void }) {
  const emailPrimary = (profile.primaryContact ?? "Email") === "Email";
  const primary = emailPrimary ? profile.email : profile.phoneNumber;
  const secondary = emailPrimary ? profile.phoneNumber : profile.email;
  const secondaryVerified = emailPrimary ? !!profile.phoneVerified : !!profile.emailVerified;
  const noun = emailPrimary ? "رقم الجوال" : "البريد الإلكتروني";
  const [editing, setEditing] = useState(false);
  const [value, setValue] = useState("");
  const [code, setCode] = useState("");
  const [awaiting, setAwaiting] = useState(!!secondary && !secondaryVerified);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const [note, setNote] = useState("");

  async function run(fn: () => Promise<unknown>, ok: string, after?: () => void) {
    setBusy(true); setError(null); setNote("");
    try { await fn(); setNote(ok); after?.(); onChange(); } catch (e) { setError(e); } finally { setBusy(false); }
  }
  const send = (e: FormEvent) => {
    e.preventDefault();
    return run(() => put("/me/contact", { identifier: value.trim() }), "أرسلنا رمز التحقق. أدخله لاعتماد " + noun + ".", () => { setEditing(false); setAwaiting(true); setCode(""); });
  };
  const verify = (e: FormEvent) => {
    e.preventDefault();
    return run(() => post("/me/contact/verify", { code }), "تم اعتماد " + noun + ".", () => { setAwaiting(false); setCode(""); setValue(""); });
  };
  const remove = () => run(() => del("/me/contact"), "تم الحذف.", () => { setAwaiting(false); setEditing(false); setValue(""); setCode(""); });

  return (
    <section className="card contacts-card">
      <h2>وسائل التواصل</h2>
      <p className="hint">وسيلة دخولك هي الأساسية ولا تُغيَّر من هنا. الوسيلة الإضافية للتواصل والإشعارات فقط، ولا تُستخدم لتسجيل الدخول.</p>
      <dl className="profile-contact">
        <dt>{emailPrimary ? "البريد (للدخول)" : "الجوال (للدخول)"}</dt>
        <dd><span dir="ltr">{primary}</span> <StatusPill tone="ok">موثّق</StatusPill></dd>
        <dt>{noun}</dt>
        <dd>
          {secondary
            ? <><span dir="ltr">{secondary}</span> {secondaryVerified ? <StatusPill tone="ok">موثّق</StatusPill> : <StatusPill tone="warn">غير موثّق</StatusPill>}</>
            : <span className="meta">لم يُضف بعد</span>}
        </dd>
      </dl>

      {awaiting && secondary && !secondaryVerified && !editing && (
        <form onSubmit={verify} className="form">
          <OtpInput value={code} onChange={setCode} label={"رمز التحقق لـ" + noun} autoFocus />
          <div className="action-bar">
            <button className="primary" disabled={busy || code.length < 6}>تأكيد</button>
            <button type="button" className="btn-link inline-action" disabled={busy} onClick={() => run(() => put("/me/contact", { identifier: secondary }), "أعدنا إرسال الرمز.")}>إعادة إرسال الرمز</button>
          </div>
        </form>
      )}

      {editing ? (
        <form onSubmit={send} className="form">
          <label>{noun}
            <input dir="ltr" value={value} onChange={e => setValue(e.target.value)} required maxLength={256}
              inputMode={emailPrimary ? "tel" : "email"} placeholder={emailPrimary ? "05xxxxxxxx" : "name@example.com"} autoComplete={emailPrimary ? "tel" : "email"} />
          </label>
          <div className="action-bar">
            <button className="primary" disabled={busy || !value.trim()}>إرسال رمز التحقق</button>
            <button type="button" className="btn-link inline-action" onClick={() => { setEditing(false); setValue(""); setError(null); }}>إلغاء</button>
          </div>
        </form>
      ) : (
        <div className="action-bar">
          <button type="button" className="secondary" disabled={busy} onClick={() => { setEditing(true); setValue(secondary ?? ""); setNote(""); setError(null); }}>
            {secondary ? "تعديل " + noun : "إضافة " + noun}
          </button>
          {secondary && <button type="button" className="btn-link inline-action" disabled={busy} onClick={remove}>حذف</button>}
        </div>
      )}
      <ErrorNote error={error} />
      {note && <p role="status" className="hint ok">{note}</p>}
    </section>
  );
}

export function ProfilePage() {
  const { user } = useAuth();
  const p = useLoad(() => get<Profile>("/me/profile"), []);
  const cities = useLoad(() => get<City[]>("/cities"), []);
  const [fullName, setFullName] = useState("");
  const [displayName, setDisplayName] = useState("");
  const [cityId, setCityId] = useState("");
  const [gender, setGender] = useState("");
  const [dob, setDob] = useState("");
  const [note, setNote] = useState("");
  const [error, setError] = useState<unknown>(null);

  useEffect(() => {
    if (p.data) { setGender(p.data.gender ?? ""); setDob(p.data.dateOfBirth ?? ""); setFullName(p.data.fullName); setDisplayName(p.data.displayName); setCityId(p.data.cityId ? String(p.data.cityId) : ""); }
  }, [p.data]);

  async function save(e: FormEvent) {
    e.preventDefault(); setError(null); setNote("");
    try {
      await put("/me/profile", { fullName: fullName.trim(), displayName: displayName.trim(), locale: p.data?.locale ?? "ar", cityId: cityId ? Number(cityId) : null, ...personalBody(gender, dob) });
      setNote("تم حفظ بياناتك.");
      p.reload();
    } catch (err) { setError(err); }
  }

  const data = p.data;
  return (
    <Page title="ملفي الشخصي" lead="صورتك وبياناتك كما تظهر لك وللمدرسين.">
      <ErrorNote error={p.error} /><Busy load={p} />
      {data && (
        <div className="profile-page">
          <section className="card profile-hero">
            <AvatarEditor profile={data} onChange={p.reload} />
            <div className="profile-id">
              <h2>{data.displayName}</h2>
              <p className="meta">{data.fullName}</p>
              <p className="profile-roles">{data.roles.map(r => <span key={r} className="chip mode">{roleAr[r] ?? r}</span>)}</p>
              <dl className="profile-contact">
                {data.email && <><dt>البريد</dt><dd dir="ltr">{data.email}</dd></>}
                {data.phoneNumber && <><dt>الجوال</dt><dd dir="ltr">{data.phoneNumber}</dd></>}
              </dl>
            </div>
          </section>

          <section className="card">
            <h2>بياناتي</h2>
            <form onSubmit={save} className="form cols">
              <label>الاسم الكامل<input value={fullName} onChange={e => setFullName(e.target.value)} required minLength={3} maxLength={150} /></label>
              <label>الاسم المعروض<input value={displayName} onChange={e => setDisplayName(e.target.value)} required maxLength={60} /></label>
              <GenderField value={gender} onChange={setGender} />
              <BirthDateField value={dob} onChange={setDob} />
              <label>المدينة
                <select value={cityId} onChange={e => setCityId(e.target.value)}>
                  <option value="">غير محددة</option>
                  {cities.data?.map(c => <option key={c.id} value={c.id}>{c.nameAr}</option>)}
                </select>
              </label>
              <div className="wide"><ErrorNote error={error} /></div>
              {note && <p role="status" className="hint ok wide">{note}</p>}
              <button className="primary">حفظ التغييرات</button>
            </form>
          </section>

          <ContactsCard profile={data} onChange={p.reload} />

          <section className="card quick-links">
            <h2>روابط سريعة</h2>
            <p>
              {isCustomer(user) && <><Link to="/bookings">حجوزاتي</Link><Link to="/favorites">المفضلة</Link><Link to="/addresses">العناوين</Link></>}
              {user?.roles.includes("Teacher") && <Link to="/teacher">لوحة المدرس</Link>}
              <Link to="/account">الحساب والأمان والخصوصية</Link>
              <Link to="/notifications">الإشعارات</Link>
            </p>
          </section>
        </div>
      )}
    </Page>
  );
}
