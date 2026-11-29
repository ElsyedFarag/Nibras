import { useState, type FormEvent } from "react";
import { OtpInput, OTP_LENGTH } from "../otp";
import { Link, useLocation, useNavigate } from "react-router-dom";
import { api } from "../api";
import { useCaptcha } from "../captcha";
import { ErrorNote } from "../ui";
import { useFeedback } from "../feedback";
import { AuthLayout, PasswordField, PasswordRules, WaitNote, maskIdentifier, useCountdown, useRetryAfter } from "../authui";

export function ForgotPassword() {
  const nav = useNavigate();
  const [identifier, setIdentifier] = useState("");
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);
  const wait = useRetryAfter(error);
  const cap = useCaptcha();
  async function submit(e: FormEvent) {
    e.preventDefault(); setBusy(true); setError(null);
    try {
      await api("POST", "/auth/forgot-password", { identifier: identifier.trim(), captchaToken: cap.token }, { anonymous: true });
      nav("/reset-password", { state: { identifier: identifier.trim() } });
    } catch (err) { setError(err); cap.reset(); } finally { setBusy(false); }
  }
  return (
    <AuthLayout title="استعادة كلمة المرور" lead="أدخل جوالك أو بريدك وسنرسل لك رمزًا لإنشاء كلمة مرور جديدة.">
      <form onSubmit={submit} className="form">
        <label>الجوال أو البريد الإلكتروني
          <input value={identifier} onChange={e => setIdentifier(e.target.value)} dir="ltr" autoComplete="username" inputMode="email" autoCapitalize="none" spellCheck={false} autoFocus required />
        </label>
        {cap.widget}
        <ErrorNote error={error} />
        <button className="primary" disabled={busy || !cap.ready || wait > 0}>{busy ? "جارٍ الإرسال…" : "إرسال رمز الاستعادة"}</button>
        <WaitNote left={wait} />
        <p className="hint">إن كان الحساب موجودًا سيصلك رمز. لا نكشف إن كان الحساب مسجلًا أم لا.</p>
      </form>
      <p className="auth-alt"><Link to="/login">← العودة لتسجيل الدخول</Link></p>
    </AuthLayout>
  );
}

export function ResetPassword() {
  const nav = useNavigate();
  const fb = useFeedback();
  const initial = (useLocation().state as { identifier?: string } | null)?.identifier ?? "";
  const [identifier, setIdentifier] = useState(initial);
  const [code, setCode] = useState("");
  const [password, setPassword] = useState("");
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);
  const [note, setNote] = useState("");
  const wait = useCountdown(60);
  const lock = useRetryAfter(error);
  async function submit(e: FormEvent) {
    e.preventDefault(); setBusy(true); setError(null);
    try {
      await api("POST", "/auth/reset-password", { identifier: identifier.trim(), code: code.trim(), newPassword: password }, { anonymous: true });
      fb.success("غُيّرت كلمة المرور. سجّل الدخول بها الآن.");
      nav("/login", { replace: true, state: { identifier: identifier.trim(), notice: "غُيّرت كلمة المرور بنجاح. سجّل الدخول بكلمتك الجديدة." } });
    } catch (err) { setError(err); } finally { setBusy(false); }
  }
  async function resend() {
    setError(null);
    try {
      await api("POST", "/auth/forgot-password", { identifier: identifier.trim() }, { anonymous: true });
      setNote("إن كانت البيانات صحيحة فقد أرسلنا رمزًا جديدًا."); wait.restart();
    } catch (err) { setError(err); }
  }
  return (
    <AuthLayout title="كلمة مرور جديدة"
      lead={initial ? `أدخل الرمز الذي أرسلناه إلى ${maskIdentifier(initial)} ثم اختر كلمة مرور جديدة.` : "أدخل الرمز الذي وصلك ثم اختر كلمة مرور جديدة."}>
      <form onSubmit={submit} className="form">
        <label>الجوال أو البريد الإلكتروني
          <input value={identifier} onChange={e => setIdentifier(e.target.value)} dir="ltr" autoComplete="username" required />
        </label>
        <OtpInput value={code} onChange={setCode} label="رمز التحقق" />
        <PasswordField label="كلمة المرور الجديدة" value={password} onChange={setPassword} autoComplete="new-password" describedBy="pw-rules" />
        <PasswordRules value={password} id="pw-rules" />
        <ErrorNote error={error} />
        {note && <p className="notice" role="status">{note}</p>}
        <button className="primary" disabled={busy || lock > 0 || code.length !== OTP_LENGTH}>{busy ? "جارٍ الحفظ…" : "تغيير كلمة المرور"}</button>
        <WaitNote left={lock} />
        <p className="auth-links">
          {wait.left > 0
            ? <span className="hint">يمكنك طلب رمز جديد بعد {wait.left} ثانية</span>
            : <button type="button" className="link" onClick={resend}>أرسل رمزًا جديدًا</button>}
        </p>
        <p className="hint">بعد التغيير تُغلق جلساتك القديمة وتسجّل الدخول من جديد.</p>
      </form>
    </AuthLayout>
  );
}
