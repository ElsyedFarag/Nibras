import { useEffect, useState, type FormEvent } from "react";
import { del, download, get, post, put } from "../api";
import { useAuth } from "../auth";
import { formatWhen } from "../labels";
import type { DataRequest, Dependent, MyReferral, Profile, RequiredConsent, Session } from "../types";
import { Empty, ErrorNote, Page, useLoad, Busy } from "../ui";
import { useFeedback } from "../feedback";
import { TwoFactorCard } from "../twofactor";
import { BirthDateField, GenderField, personalBody } from "../personal";

const relationAr: Record<string, string> = { Father: "أب", Mother: "أم", Guardian: "وصي", Other: "آخر" };
const docAr: Record<string, string> = { Terms: "الشروط والأحكام", Privacy: "سياسة الخصوصية", GuardianData: "موافقة بيانات القاصر" };

const roleLabel: Record<string, string> = { Student: "طالب", Parent: "ولي أمر", Teacher: "مدرس", Admin: "مدير النظام", Support: "الدعم", Finance: "المالية", TeacherReviewer: "مراجع المدرسين" };
function ProfileForm() {
  const fb = useFeedback();
  const p = useLoad(() => get<Profile>("/me/profile"), []);
  const [fullName, setFullName] = useState("");
  const [displayName, setDisplayName] = useState("");
  const [gender, setGender] = useState("");
  const [dob, setDob] = useState("");
  const [note, setNote] = useState("");
  const [error, setError] = useState<unknown>(null);
  useEffect(() => { if (p.data) { setFullName(p.data.fullName); setDisplayName(p.data.displayName); setGender(p.data.gender ?? ""); setDob(p.data.dateOfBirth ?? ""); } }, [p.data]);
  async function submit(e: FormEvent) {
    e.preventDefault(); setError(null); setNote("");
    try {
      await put("/me/profile", { fullName: fullName.trim(), displayName: displayName.trim(), locale: p.data?.locale ?? "ar", cityId: p.data?.cityId ?? null, ...personalBody(gender, dob) });
      setNote("تم الحفظ."); fb.success("حُفظت بياناتك.");
    } catch (err) { setError(err); }
  }
  return (
    <section className="card">
      <h2>بياناتي</h2>
      <ErrorNote error={p.error} /><Busy load={p} />
      {p.data && (
        <form onSubmit={submit} className="form">
          <dl className="profile-contact account-facts">
            <dt>نوع الحساب</dt><dd>{p.data.roles.map(r => roleLabel[r] ?? r).join("، ")}</dd>
            <dt>{(p.data.primaryContact ?? "Email") === "Phone" ? "الجوال (للدخول)" : "البريد (للدخول)"}</dt>
            <dd dir="ltr">{(p.data.primaryContact ?? "Email") === "Phone" ? p.data.phoneNumber : p.data.email}</dd>
          </dl>
          <label>الاسم الكامل<input value={fullName} onChange={e => setFullName(e.target.value)} required /></label>
          <label>الاسم المعروض<input value={displayName} onChange={e => setDisplayName(e.target.value)} required /></label>
          <GenderField value={gender} onChange={setGender} />
          <BirthDateField value={dob} onChange={setDob} />
          <ErrorNote error={error} />
          {note && <p role="status" className="hint">{note}</p>}
          <button className="primary">حفظ</button>
        </form>
      )}
    </section>
  );
}

function Consents() {
  const fb = useFeedback();
  const c = useLoad(() => get<RequiredConsent[]>("/me/consents/required"), []);
  const [error, setError] = useState<unknown>(null);
  if (!c.data || c.data.length === 0) return null;
  return (
    <section className="card">
      <h2>موافقات مطلوبة</h2>
      <ErrorNote error={c.error ?? error} />
      {c.data.map(x => (
        <p key={x.documentType}>{docAr[x.documentType] ?? x.documentType} (الإصدار {x.version}){" "}
          <button className="primary" onClick={async () => { setError(null); try { await post("/me/consents", { documentType: x.documentType, version: x.version }); fb.success("سُجّلت موافقتك."); c.reload(); } catch (e) { setError(e); } }}>أوافق</button>
        </p>
      ))}
    </section>
  );
}

function Dependents() {
  const fb = useFeedback();
  const d = useLoad(() => get<Dependent[]>("/me/dependents"), []);
  const [f, setF] = useState({ fullName: "", gender: "Male", dateOfBirth: "", relationship: "Father" });
  const [error, setError] = useState<unknown>(null);
  async function submit(e: FormEvent) {
    e.preventDefault(); setError(null);
    try {
      await post("/me/dependents", { ...f, fullName: f.fullName.trim(), guardianDataConsentVersion: "1.0" });
      setF({ fullName: "", gender: "Male", dateOfBirth: "", relationship: "Father" });
      fb.success("أُضيف الابن/الابنة. يمكنك الآن الحجز له.");
      d.reload();
    } catch (err) { setError(err); }
  }
  return (
    <section className="card">
      <h2>أبنائي</h2>
      <ErrorNote error={d.error} /><Busy load={d} />
      {d.data?.length === 0 && <Empty>لم تضف أحدًا بعد. أضف ابنك أو ابنتك ليتمكّن من الحجز باسمه.</Empty>}
      <ul className="records">{d.data?.map(x => <li key={x.id}>{x.fullName} — {relationAr[x.relationship] ?? x.relationship}</li>)}</ul>
      <form onSubmit={submit} className="form">
        <label>الاسم الكامل<input value={f.fullName} onChange={e => setF({ ...f, fullName: e.target.value })} required /></label>
        <label>الجنس
          <select value={f.gender} onChange={e => setF({ ...f, gender: e.target.value })}><option value="Male">ذكر</option><option value="Female">أنثى</option></select>
        </label>
        <label>تاريخ الميلاد<input type="date" value={f.dateOfBirth} onChange={e => setF({ ...f, dateOfBirth: e.target.value })} required /></label>
        <label>صلتك به
          <select value={f.relationship} onChange={e => setF({ ...f, relationship: e.target.value })}>
            {Object.entries(relationAr).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
          </select>
        </label>
        <ErrorNote error={error} />
        <button className="primary">إضافة</button>
        <p className="hint">بإضافة قاصر توافق على معالجة بياناته لغرض الحجز فقط.</p>
      </form>
    </section>
  );
}

function Sessions() {
  const fb = useFeedback();
  const s = useLoad(() => get<Session[]>("/me/sessions"), []);
  const [error, setError] = useState<unknown>(null);
  return (
    <section className="card">
      <h2>الأجهزة المسجّلة</h2>
      <ErrorNote error={s.error ?? error} />
      <ul className="records">
        {s.data?.map(x => (
          <li key={x.familyId}>
            {x.deviceInfo ?? "جهاز غير معروف"} • آخر نشاط {formatWhen(x.lastActiveUtc)}{x.isCurrent && " (هذا الجهاز)"}{" "}
            {!x.isCurrent && <button onClick={async () => {
              setError(null);
              if (!(await fb.confirm({ title: "إنهاء هذه الجلسة؟", message: "سيُسجَّل خروج ذلك الجهاز.", confirmText: "إنهاء الجلسة", tone: "warning" }))) return;
              try { await del(`/me/sessions/${x.familyId}`); fb.success("أُنهيت الجلسة."); s.reload(); } catch (e) { setError(e); }
            }}>إنهاء الجلسة</button>}
          </li>
        ))}
      </ul>
    </section>
  );
}

const dataTypeAr: Record<string, string> = { Access: "اطلاع على بياناتي", Correction: "تصحيح بيانات", Deletion: "حذف حسابي", Objection: "اعتراض على معالجة" };
export const dataStatusAr: Record<string, string> = { Open: "مفتوح", InProgress: "قيد المعالجة", Completed: "مكتمل", Rejected: "مرفوض" };

/** حقوق صاحب البيانات (القسم 12.3): تصدير ذاتي وطلبات اطلاع/تصحيح/حذف/اعتراض بمهلة محددة. */
function PrivacyRights() {
  const fb = useFeedback();
  const list = useLoad(() => get<DataRequest[]>("/me/data-requests"), []);
  const [type, setType] = useState("Correction");
  const [details, setDetails] = useState("");
  const [error, setError] = useState<unknown>(null);
  const [note, setNote] = useState("");

  async function submit(e: FormEvent) {
    e.preventDefault(); setError(null); setNote("");
    try {
      await post("/me/data-requests", { type, details: details.trim() });
      setDetails(""); setNote("تم استلام طلبك وسنردّ خلال المهلة المحددة."); fb.success("تم استلام طلبك."); list.reload();
    } catch (err) { setError(err); }
  }
  async function exportData() {
    setError(null);
    try { await download("/me/data-export", "nibras-my-data.json"); } catch (err) { setError(err); }
  }
  return (
    <section className="card">
      <h2>خصوصيتي وبياناتي</h2>
      <button type="button" onClick={exportData}>تنزيل نسخة من بياناتي</button>
      <form onSubmit={submit} className="form">
        <label>نوع الطلب
          <select value={type} onChange={e => setType(e.target.value)}>
            {Object.entries(dataTypeAr).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
          </select>
        </label>
        <label>التفاصيل<textarea value={details} maxLength={2000} onChange={e => setDetails(e.target.value)} required /></label>
        <ErrorNote error={error ?? list.error} />
        {note && <p role="status" className="hint">{note}</p>}
        <button className="primary">إرسال الطلب</button>
      </form>
      {list.data && list.data.length === 0 && <Empty>لا توجد طلبات.</Empty>}
      <ul className="records">
        {list.data?.map(r => (
          <li key={r.id}>
            <strong>{dataTypeAr[r.type]}</strong> — {dataStatusAr[r.status]}
            {r.isOverdue && " (متأخر)"}
            <span className="meta"> · المهلة: {formatWhen(r.dueAtUtc)}</span>
            {r.resolutionNote && <p className="meta">{r.resolutionNote}</p>}
          </li>
        ))}
      </ul>
    </section>
  );
}

function Referral() {
  const fb = useFeedback();
  const r = useLoad(() => get<MyReferral>("/me/referral"), []);
  const link = r.data ? `${window.location.origin}/register?ref=${encodeURIComponent(r.data.code)}` : "";
  async function copy() {
    try { await navigator.clipboard.writeText(link); fb.success("نُسخ رابط الدعوة."); }
    catch { fb.error("تعذّر النسخ. انسخ الكود يدويًا."); }
  }
  return (
    <section className="card">
      <h2>ادعُ صديقًا</h2>
      <ErrorNote error={r.error} /><Busy load={r} />
      {r.data && (
        <>
          <p className="hint">
            شارك كودك. عندما يُكمل صديقك أول حصة له تحصل أنت وهو على كوبون خصم {r.data.rewardAmount} ريال
            (صالح {r.data.rewardValidDays} يومًا) على حجزكما القادم.
          </p>
          <p className="referral-code" dir="ltr" aria-label="كود الدعوة">{r.data.code}</p>
          <button type="button" className="primary" onClick={copy}>نسخ رابط الدعوة</button>
          <p className="meta">دعوت {r.data.invited} · أكملوا أول حصة {r.data.rewarded}</p>
        </>
      )}
    </section>
  );
}

export function Account() {
  const { user } = useAuth();
  return (
    <Page title="حسابي" lead="بياناتك الشخصية وأمان الدخول وحقوقك في الخصوصية.">
      <ProfileForm />
      <Consents />
      <TwoFactorCard />
      {(user?.roles.includes("Student") || user?.roles.includes("Parent")) && <Referral />}
      {user?.roles.includes("Parent") && <Dependents />}
      <Sessions />
      <PrivacyRights />
    </Page>
  );
}
