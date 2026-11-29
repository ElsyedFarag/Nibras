import { useState, type FormEvent } from "react";
import { OtpInput, OTP_LENGTH } from "../otp";
import { Link, useLocation, useNavigate, useSearchParams } from "react-router-dom";
import { api, ApiError } from "../api";
import { useAuth } from "../auth";
import { useCaptcha } from "../captcha";
import { ErrorNote } from "../ui";
import { useFeedback } from "../feedback";
import { AuthLayout, Choice, PasswordField, PasswordRules, identifierKind, maskIdentifier, pageReason, useCountdown, useRetryAfter, WaitNote } from "../authui";

const field = (e: unknown, name: string) => (e instanceof ApiError ? e.fieldMessage(name) : undefined);

interface AuthState { from?: string; reason?: string; notice?: string; identifier?: string }
const useAuthState = () => (useLocation().state as AuthState | null) ?? {};

const kindHint = (v: string) => {
  const k = identifierKind(v);
  return k === "phone" ? "جوال سعودي — سيصلك الرمز برسالة نصية." : k === "email" ? "بريد إلكتروني — سيصلك الرمز على بريدك." : null;
};

export function Login() {
  const { login } = useAuth();
  const nav = useNavigate();
  const st = useAuthState();
  const from = st.from ?? "/";
  const why = st.reason ?? (st.from ? pageReason(st.from) : undefined);
  const [identifier, setIdentifier] = useState(st.identifier ?? "");
  const [password, setPassword] = useState("");
  const [code, setCode] = useState("");
  const [needCode, setNeedCode] = useState(false);
  const [needSetup, setNeedSetup] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);
  const wait = useRetryAfter(error);

  /** حساب سُجّل ولم يُفعَّل بعد: نرسل رمزًا جديدًا وننقل المستخدم لصفحة التأكيد بدل رسالة خطأ لا تدلّه على الخطوة التالية. */
  async function continueVerification() {
    const id = identifier.trim();
    let sent = true;
    try { await api("POST", "/auth/resend-otp", { identifier: id }, { anonymous: true }); } catch { sent = false; }
    nav("/verify", { replace: true, state: {
      identifier: id, from,
      notice: sent ? "حسابك غير مفعّل بعد. أرسلنا إليك رمز تحقق جديدًا، أدخله لإكمال التفعيل ثم سجّل الدخول."
        : "حسابك غير مفعّل بعد. أدخل الرمز الذي وصلك سابقًا، أو اطلب رمزًا جديدًا."
    } });
  }

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true); setError(null);
    try {
      if (code.trim()) await login(identifier.trim(), password, code.trim());
      else await login(identifier.trim(), password);
      nav(from, { replace: true });
    } catch (err) {
      // حسابات الإدارة التي فعّلت المصادقة الثنائية تتطلب الرمز: نُظهر الحقل ونطلبه بدل رسالة خطأ عامة
      if (err instanceof ApiError && err.code === "TWO_FACTOR_REQUIRED") setNeedCode(true);
      else if (err instanceof ApiError && err.code === "TWO_FACTOR_SETUP_REQUIRED") { setError(err); setNeedSetup(true); }
      else if (err instanceof ApiError && err.code === "ACCOUNT_NOT_VERIFIED") await continueVerification();
      else setError(err);
    } finally { setBusy(false); }
  }

  return (
    <AuthLayout title="تسجيل الدخول" lead="أهلًا بعودتك. أكمل من حيث توقفت.">
      {st.notice && <p className="notice" role="status">{st.notice}</p>}
      {!st.notice && why && <p className="notice" role="status">سجّل الدخول للوصول إلى {why}.</p>}
      <form onSubmit={submit} className="form">
        <label>الجوال أو البريد الإلكتروني
          <input value={identifier} onChange={e => setIdentifier(e.target.value)} autoComplete="username" dir="ltr" inputMode="email" autoCapitalize="none" spellCheck={false} autoFocus={!st.identifier} required />
        </label>
        <PasswordField label="كلمة المرور" value={password} onChange={setPassword} autoComplete="current-password" autoFocus={!!st.identifier} />
        {needCode && (
          <OtpInput value={code} onChange={setCode} label="رمز المصادقة الثنائية (من تطبيق المصادقة)" autoFocus />
        )}
        <ErrorNote error={error} />
        {needSetup && <p className="hint"><Link to="/two-factor-setup">فعّل المصادقة الثنائية الآن</Link></p>}
        <button className="primary" disabled={busy || wait > 0}>{busy ? "جارٍ الدخول…" : "تسجيل الدخول"}</button>
        <WaitNote left={wait} />
        <p className="auth-links"><Link to="/forgot-password">نسيت كلمة المرور؟</Link></p>
      </form>
      <p className="auth-alt">ليس لديك حساب؟ <Link to="/register" state={st.from ? { from: st.from } : undefined}>أنشئ حسابًا مجانًا</Link></p>
    </AuthLayout>
  );
}

const STEPS = ["بياناتك", "تأكيد الحساب", "ابدأ التعلّم"];

export function Register() {
  const nav = useNavigate();
  const st = useAuthState();
  const [params] = useSearchParams();
  const [f, setF] = useState({ identifier: "", password: "", fullName: "", role: "Student", gender: "Male", adult: false, referral: (params.get("ref") ?? "").slice(0, 32) });
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);
  const set = (k: keyof typeof f, v: string | boolean) => setF(s => ({ ...s, [k]: v }));
  const hint = kindHint(f.identifier);
  const wait = useRetryAfter(error);
  const cap = useCaptcha();

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true); setError(null);
    try {
      await api("POST", "/auth/register", {
        identifier: f.identifier.trim(), password: f.password, fullName: f.fullName.trim(), role: f.role,
        gender: f.gender, confirmedAdult: f.adult, termsVersion: "1.0", privacyVersion: "1.0",
        referralCode: f.referral.trim() || null, captchaToken: cap.token
      }, { anonymous: true });
      nav("/verify", { state: { identifier: f.identifier.trim(), from: st.from } });
    } catch (err) { setError(err); cap.reset(); } finally { setBusy(false); }
  }

  return (
    <AuthLayout title="إنشاء حساب" lead="دقيقة واحدة وتبدأ بحجز أول حصة." steps={STEPS} step={0}>
      <form onSubmit={submit} className="form">
        <Choice legend="أنا" name="role" value={f.role} onChange={v => set("role", v)} options={[
          { value: "Student", label: "طالب" }, { value: "Parent", label: "ولي أمر" }, { value: "Teacher", label: "مدرس" }]} />
        <label>الاسم الكامل
          <input value={f.fullName} onChange={e => set("fullName", e.target.value)} autoComplete="name" required />
          <small className="error">{field(error, "fullName")}</small>
        </label>
        <label>الجوال (+9665…) أو البريد
          <input value={f.identifier} onChange={e => set("identifier", e.target.value)} dir="ltr" autoComplete="username" inputMode="email" autoCapitalize="none" spellCheck={false} required />
          {hint && <small className="hint ok">{hint}</small>}
          <small className="error">{field(error, "identifier")}</small>
        </label>
        <PasswordField label="كلمة المرور" value={f.password} onChange={v => set("password", v)} autoComplete="new-password" error={field(error, "password")} describedBy="pw-rules" />
        <PasswordRules value={f.password} id="pw-rules" />
        <Choice legend="الجنس" name="gender" value={f.gender} onChange={v => set("gender", v)} options={[
          { value: "Male", label: "ذكر" }, { value: "Female", label: "أنثى" }]} />
        <label>كود دعوة (اختياري)
          <input value={f.referral} onChange={e => set("referral", e.target.value)} dir="ltr" maxLength={32} autoComplete="off" />
        </label>
        <label className="check">
          <input type="checkbox" checked={f.adult} onChange={e => set("adult", e.target.checked)} />
          <span>أؤكد أن عمري 18 سنة أو أكثر وأوافق على <Link to="/terms" target="_blank">الشروط</Link> و<Link to="/privacy" target="_blank">سياسة الخصوصية</Link></span>
        </label>
        {cap.widget}
        <ErrorNote error={error} />
        <button className="primary" disabled={busy || !f.adult || !cap.ready || wait > 0}>{busy ? "جارٍ الإنشاء…" : "إنشاء الحساب"}</button>
        <WaitNote left={wait} />
      </form>
      <p className="auth-alt">لديك حساب؟ <Link to="/login" state={st.from ? { from: st.from } : undefined}>سجّل الدخول</Link></p>
    </AuthLayout>
  );
}

export function VerifyOtp() {
  const nav = useNavigate();
  const fb = useFeedback();
  const st = useAuthState();
  const [identifier, setIdentifier] = useState(st.identifier ?? "");
  const [code, setCode] = useState("");
  const [error, setError] = useState<unknown>(null);
  const [note, setNote] = useState("");
  const [busy, setBusy] = useState(false);
  const wait = useCountdown(60);
  const known = !!st.identifier;
  const lock = useRetryAfter(error);

  async function submit(e: FormEvent) {
    e.preventDefault(); setError(null); setBusy(true);
    try {
      await api("POST", "/auth/verify-otp", { identifier: identifier.trim(), code: code.trim() }, { anonymous: true });
      fb.success("تم تأكيد حسابك. سجّل الدخول للبدء.", { title: "أهلًا بك في نبراس" });
      nav("/login", { replace: true, state: { identifier: identifier.trim(), from: st.from, notice: "تم تأكيد حسابك بنجاح. سجّل الدخول للمتابعة." } });
    } catch (err) { setError(err); } finally { setBusy(false); }
  }
  async function resend() {
    setError(null);
    try {
      await api("POST", "/auth/resend-otp", { identifier: identifier.trim() }, { anonymous: true });
      setNote("إن كانت البيانات صحيحة فقد أرسلنا رمزًا جديدًا."); wait.restart();
    } catch (err) { setError(err); }
  }

  return (
    <AuthLayout title="تأكيد الحساب" steps={STEPS} step={1}
      lead={known ? `أرسلنا رمزًا من 6 أرقام إلى ${maskIdentifier(identifier)}. أدخله لتفعيل حسابك.` : "أدخل الجوال أو البريد والرمز الذي وصلك."}>
      <form onSubmit={submit} className="form">
        {!known && (
          <label>الجوال أو البريد
            <input value={identifier} onChange={e => setIdentifier(e.target.value)} dir="ltr" autoComplete="username" required />
          </label>
        )}
        {st.notice && !note && <p className="notice" role="status">{st.notice}</p>}
        <OtpInput value={code} onChange={setCode} label="رمز التحقق" autoFocus />
        <ErrorNote error={error} />
        {note && <p className="notice" role="status">{note}</p>}
        <button className="primary" disabled={busy || lock > 0 || code.length !== OTP_LENGTH}>{busy ? "جارٍ التأكيد…" : "تأكيد"}</button>
        <WaitNote left={lock} />
        <p className="auth-links">
          {wait.left > 0
            ? <span className="hint">يمكنك طلب رمز جديد بعد {wait.left} ثانية</span>
            : <button type="button" className="link" onClick={resend}>أرسل رمزًا جديدًا</button>}
        </p>
      </form>
      {known && <p className="auth-alt">رقم خاطئ؟ <Link to="/register">عدّل بياناتك</Link></p>}
    </AuthLayout>
  );
}
