import { useEffect, useId, useState, useSyncExternalStore, type ReactNode } from "react";
import { Link, useLocation, useNavigate } from "react-router-dom";
import { ApiError, del, get, put } from "./api";
import { isCustomer, useAuth } from "./auth";
import { useFeedback } from "./feedback";
import { errorMessage } from "./ui";

/* ───────────── مساعدات صغيرة ───────────── */

/** مسار العودة بعد الدخول: المسار مع الاستعلام، ولا نعيد المستخدم إلى صفحات الدخول نفسها. */
export const returnPath = (loc: { pathname: string; search?: string }) => {
  const p = loc.pathname + (loc.search ?? "");
  return /^\/(login|register|verify|forgot-password|reset-password)/.test(p) ? "/" : p;
};

const reasons: [RegExp, string][] = [
  [/^\/bookings/, "حجوزاتك"], [/^\/favorites/, "قائمة مفضلتك"], [/^\/addresses/, "عناوينك"],
  [/^\/notifications/, "إشعاراتك"], [/^\/support/, "الدعم الفني"], [/^\/account/, "إعدادات حسابك"],
  [/^\/profile/, "ملفك الشخصي"], [/^\/teacher/, "لوحة المدرس"], [/^\/admin/, "لوحة الإدارة"], [/^\/teachers\//, "حجز الحصة"]
];
/** اسم الصفحة المطلوبة بصياغة تُكمل «سجّل الدخول للوصول إلى …». */
export const pageReason = (path: string) => reasons.find(([r]) => r.test(path))?.[1];

/** نوع المُعرِّف المكتوب: جوال أم بريد (للتلميح الحي تحت الحقل). */
export function identifierKind(v: string): "email" | "phone" | null {
  const s = v.trim();
  if (!s) return null;
  if (s.includes("@")) return "email";
  return /^\+?\d[\d\s-]{5,}$/.test(s) ? "phone" : null;
}

/** إخفاء وسط المُعرِّف عند عرضه: +96655•••••50 / a•••@mail.com */
export function maskIdentifier(v: string): string {
  const s = v.trim();
  if (s.includes("@")) { const [u, d] = s.split("@"); return `${u.slice(0, 1)}•••@${d}`; }
  return s.length > 6 ? `${s.slice(0, 6)}•••••${s.slice(-2)}` : s;
}

/** عدّاد تنازلي (ثوانٍ) لإعادة إرسال الرمز؛ restart() يعيد البدء. */
export function useCountdown(start: number) {
  const [left, setLeft] = useState(start);
  useEffect(() => {
    if (left <= 0) return;
    const t = window.setTimeout(() => setLeft(x => x - 1), 1000);
    return () => window.clearTimeout(t);
  }, [left]);
  return { left, restart: () => setLeft(start) };
}

/** عدّ تنازلي حي بعد رفض 429: يرجع الثواني المتبقية (0 = يمكن المحاولة) لتعطيل الزر وإظهار الوقت. */
export function useRetryAfter(error: unknown) {
  const secs = error instanceof ApiError && error.status === 429 ? error.retryAfter ?? 0 : 0;
  const [left, setLeft] = useState(0);
  useEffect(() => { setLeft(secs); }, [error, secs]);
  useEffect(() => {
    if (left <= 0) return;
    const t = window.setTimeout(() => setLeft(x => Math.max(0, x - 1)), 1000);
    return () => window.clearTimeout(t);
  }, [left]);
  return left;
}

/** 75 ← «1:15» */
export const clock = (s: number) => `${Math.floor(s / 60)}:${String(s % 60).padStart(2, "0")}`;

/** سطر «يمكنك المحاولة بعد 0:45» تحت الزر أثناء الانتظار. */
export const WaitNote = ({ left }: { left: number }) =>
  left > 0 ? <p className="wait-note" role="status">يمكنك المحاولة بعد <b dir="ltr">{clock(left)}</b></p> : null;

export const passwordChecks = (pw: string) => [
  { ok: pw.length >= 10, label: "10 أحرف فأكثر" },
  { ok: /[A-Z]/.test(pw), label: "حرف كبير" },
  { ok: /[a-z]/.test(pw), label: "حرف صغير" },
  { ok: /\d/.test(pw), label: "رقم" }
];

/* ───────────── إطار صفحات الهوية ───────────── */

const Lamp = () => (
  <svg viewBox="0 0 32 32" aria-hidden="true" focusable="false" className="auth-lamp">
    <path d="M16 2c2.6 3.2 5.4 5.7 5.4 9.6a5.4 5.4 0 0 1-10.8 0C10.6 7.7 13.4 5.2 16 2Z" fill="#f0b23a" />
    <path d="M10 18h12l-1.4 8.2a2 2 0 0 1-2 1.6h-5.2a2 2 0 0 1-2-1.6L10 18Z" fill="none" stroke="#161b3d" strokeWidth="1.6" strokeLinejoin="round" />
    <path d="M12.5 30h7" stroke="#161b3d" strokeWidth="1.6" strokeLinecap="round" />
  </svg>
);

/** هيكل مشترك بسيط: بطاقة نموذج وسط الصفحة بشعار نبراس في أعلاها. */
export function AuthLayout({ title, lead, steps, step, children }: {
  title: string; lead?: string; steps?: string[]; step?: number; children: ReactNode;
}) {
  useEffect(() => { document.title = `${title} — نبراس`; }, [title]);
  return (
    <section className="auth">
      <div className="auth-card">
        <Link to="/" className="auth-brand"><Lamp />نبراس</Link>
        {steps && (
          <ol className="auth-steps" aria-label="مراحل إنشاء الحساب">
            {steps.map((s, i) => (
              <li key={s} className={i === step ? "now" : (step ?? 0) > i ? "done" : ""} aria-current={i === step ? "step" : undefined}>
                <b>{(step ?? 0) > i ? "✓" : i + 1}</b>{s}
              </li>
            ))}
          </ol>
        )}
        <h1>{title}</h1>
        {lead && <p className="lead">{lead}</p>}
        {children}
      </div>
    </section>
  );
}

/** حقل كلمة مرور: الزر داخل إطار الحقل ومتوسّط عموديًا، والتسمية مربوطة بـ htmlFor فلا يدخل الزر في اسمها. */
export function PasswordField({ label, value, onChange, autoComplete, error, describedBy, autoFocus }: {
  label: string; value: string; onChange: (v: string) => void; autoComplete: string; error?: string; describedBy?: string; autoFocus?: boolean;
}) {
  const [show, setShow] = useState(false);
  const id = useId();
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      <div className="pw">
        <input id={id} type={show ? "text" : "password"} value={value} onChange={e => onChange(e.target.value)}
          autoComplete={autoComplete} aria-describedby={describedBy} autoFocus={autoFocus} required />
        <button type="button" className="eye" onMouseDown={e => e.preventDefault()} onClick={() => setShow(x => !x)} aria-pressed={show} title={show ? "إخفاء كلمة المرور" : "إظهار كلمة المرور"}>
          <svg viewBox="0 0 24 24" aria-hidden="true" width="20" height="20" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
            <path d="M2 12s3.6-7 10-7 10 7 10 7-3.6 7-10 7S2 12 2 12Z" /><circle cx="12" cy="12" r="3" />
            {show && <path d="M4 4l16 16" />}
          </svg>
          <span className="sr-only">{show ? "إخفاء" : "إظهار"}</span>
        </button>
      </div>
      {error && <small className="error">{error}</small>}
    </div>
  );
}

/** قوة كلمة المرور: شريط من 4 مقاطع وأربعة شروط في شبكة 2×2، يخضرّ كل شرط عند تحققه. */
export function PasswordRules({ value, id }: { value: string; id: string }) {
  const checks = passwordChecks(value);
  const done = checks.filter(c => c.ok).length;
  const word = !value ? "" : done <= 1 ? "ضعيفة" : done <= 3 ? "متوسطة" : "قوية";
  return (
    <div id={id} className="pw-rules" aria-live="polite">
      <div className="pw-meter">
        <div className="pw-bar" data-level={value ? done : 0} aria-hidden="true"><i /><i /><i /><i /></div>
        <span className="pw-word" data-level={value ? done : 0}>{word}</span>
      </div>
      <div className="pw-chips">
        {checks.map(c => <span key={c.label} className={c.ok ? "ok" : ""}><i aria-hidden="true">{c.ok ? "✓" : ""}</i>{c.label}</span>)}
      </div>
    </div>
  );
}

/** مجموعة خيارات على شكل بطاقات (بديل أنيق للقائمة المنسدلة عند 2-3 خيارات). */
export function Choice({ legend, name, value, onChange, options }: {
  legend: string; name: string; value: string; onChange: (v: string) => void;
  options: { value: string; label: string; hint?: string }[];
}) {
  return (
    <fieldset className="choice">
      <legend>{legend}</legend>
      <div>
        {options.map(o => (
          <label key={o.value} className={value === o.value ? "on" : ""}>
            <input type="radio" name={name} value={o.value} checked={value === o.value} onChange={() => onChange(o.value)} />
            <span>{o.label}{o.hint && <small>{o.hint}</small>}</span>
          </label>
        ))}
      </div>
    </fieldset>
  );
}

/* ───────────── دعوة الضيف لتسجيل الدخول ───────────── */

/** بطاقة موحّدة تُعرض للضيف بدل الرسائل الخام: أزرار دخول وإنشاء حساب مع العودة لنفس الصفحة بعد الدخول. */
export function GuestPrompt({ title = "سجّل الدخول للمتابعة", children, compact = false }: { title?: string; children?: ReactNode; compact?: boolean }) {
  const loc = useLocation();
  const from = returnPath(loc);
  return (
    <div className={compact ? "guest compact" : "guest"} role="region" aria-label={title}>
      <span className="guest-ico" aria-hidden="true">✦</span>
      <div>
        <strong>{title}</strong>
        {children && <p>{children}</p>}
      </div>
      <div className="guest-actions">
        <Link className="button-link primary" to="/login" state={{ from }}>تسجيل الدخول</Link>
        <Link className="button-link" to="/register" state={{ from }}>إنشاء حساب</Link>
      </div>
    </div>
  );
}

/* ───────────── المفضلة (قلب في كل مكان) ───────────── */

type Store = { uid: string | null; ids: Set<string>; loaded: boolean };
let store: Store = { uid: null, ids: new Set(), loaded: false };
const subs = new Set<() => void>();
const emit = (next: Store) => { store = next; subs.forEach(f => f()); };
const useStore = () => useSyncExternalStore(cb => { subs.add(cb); return () => { subs.delete(cb); }; }, () => store);

/** يحمّل معرّفات المفضلة مرة واحدة لكل مستخدم ويشاركها بين كل القلوب في الصفحة. */
function useFavoriteIds(uid: string | null) {
  const s = useStore();
  useEffect(() => {
    if (!uid) { if (store.uid !== null) emit({ uid: null, ids: new Set(), loaded: false }); return; }
    if (store.uid === uid) return;
    emit({ uid, ids: new Set(), loaded: false });
    get<string[]>("/me/favorites/teachers/ids")
      .then(ids => { if (store.uid === uid) emit({ uid, ids: new Set(ids), loaded: true }); })
      .catch(() => { if (store.uid === uid) emit({ uid, ids: new Set(), loaded: true }); });
  }, [uid]);
  return s;
}

/** قلب المفضلة: للضيف يدعوه للدخول ثم يعيده إلى الصفحة، وللطالب/ولي الأمر يبدّل فورًا، ولغيرهما لا يظهر. */
export function FavoriteButton({ teacherId, label = false, className }: { teacherId: string; label?: boolean; className?: string }) {
  const { user } = useAuth();
  const nav = useNavigate();
  const loc = useLocation();
  const fb = useFeedback();
  const [busy, setBusy] = useState(false);
  const customer = isCustomer(user ?? null);
  const s = useFavoriteIds(customer ? user!.id : null);
  if (user && !customer) return null;
  const on = customer && s.ids.has(teacherId);
  const text = on ? "في المفضلة" : "أضِف إلى المفضلة";

  async function toggle() {
    if (!user) {
      fb.info("سجّل الدخول لحفظ المدرسين في مفضلتك.");
      nav("/login", { state: { from: returnPath(loc), reason: "المفضلة" } });
      return;
    }
    if (busy) return;
    setBusy(true);
    const next = new Set(store.ids);
    if (on) next.delete(teacherId); else next.add(teacherId);
    emit({ ...store, ids: next }); // تحديث فوري، ويُعاد عند الفشل
    try {
      if (on) { await del(`/me/favorites/teachers/${teacherId}`); fb.info("أُزيل المدرس من المفضلة."); }
      else { await put(`/me/favorites/teachers/${teacherId}`); fb.success("أُضيف المدرس إلى المفضلة."); }
    } catch (e) {
      const back = new Set(store.ids);
      if (on) back.add(teacherId); else back.delete(teacherId);
      emit({ ...store, ids: back });
      fb.error(errorMessage(e));
    } finally { setBusy(false); }
  }

  return (
    <button type="button" className={["fav-btn", on && "on", label && "with-label", className].filter(Boolean).join(" ")}
      aria-pressed={on} aria-label={on ? "إزالة من المفضلة" : "إضافة إلى المفضلة"} title={on ? "إزالة من المفضلة" : "إضافة إلى المفضلة"} onClick={toggle} disabled={busy}>
      <svg viewBox="0 0 24 24" width="20" height="20" aria-hidden="true" focusable="false">
        <path d="M12 20.5s-7.5-4.6-9.3-9.2C1.4 8 3.4 5 6.6 5c2 0 3.7 1.1 5.4 3.2C13.7 6.1 15.4 5 17.4 5c3.2 0 5.2 3 3.9 6.3-1.8 4.6-9.3 9.2-9.3 9.2Z"
          fill={on ? "currentColor" : "none"} stroke="currentColor" strokeWidth="1.8" strokeLinejoin="round" />
      </svg>
      {label && <span>{text}</span>}
    </button>
  );
}
