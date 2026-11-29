import { useState, type FormEvent } from "react";
import { OtpInput, OTP_LENGTH } from "../otp";
import { Link } from "react-router-dom";
import { post } from "../api";
import { ErrorNote, Page } from "../ui";
import { QrCode } from "../twofactor";

/** تفعيل المصادقة الثنائية لحساب إداري (FR-AUTH-08): كلمة المرور → مفتاح التطبيق → رمز تأكيد. */
export function TwoFactorSetup() {
  const [identifier, setIdentifier] = useState("");
  const [password, setPassword] = useState("");
  const [code, setCode] = useState("");
  const [setup, setSetup] = useState<{ sharedKey: string; otpAuthUri: string } | null>(null);
  const [done, setDone] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);

  async function start(e: FormEvent) {
    e.preventDefault(); setBusy(true); setError(null);
    try { setSetup(await post("/auth/two-factor/setup", { identifier: identifier.trim(), password })); }
    catch (err) { setError(err); } finally { setBusy(false); }
  }
  async function enable(e: FormEvent) {
    e.preventDefault(); setBusy(true); setError(null);
    try { await post("/auth/two-factor/enable", { identifier: identifier.trim(), password, code: code.trim() }); setDone(true); }
    catch (err) { setError(err); } finally { setBusy(false); }
  }

  if (done) {
    return (
      <Page title="تفعيل المصادقة الثنائية" narrow>
        <p>تم التفعيل. سجّل الدخول الآن وأدخل الرمز من التطبيق.</p>
        <p><Link to="/login">تسجيل الدخول</Link></p>
      </Page>
    );
  }

  return (
    <Page title="تفعيل المصادقة الثنائية" narrow>
      {!setup ? (
        <form onSubmit={start} className="form">
          <p className="hint">لحسابات الموظفين فقط. ستحتاج تطبيق مصادقة (مثل Google Authenticator أو Microsoft Authenticator).</p>
          <label>الجوال أو البريد الإلكتروني
            <input value={identifier} onChange={e => setIdentifier(e.target.value)} dir="ltr" autoComplete="username" required />
          </label>
          <label>كلمة المرور
            <input type="password" value={password} onChange={e => setPassword(e.target.value)} autoComplete="current-password" required />
          </label>
          <ErrorNote error={error} />
          <button className="primary" disabled={busy}>بدء الإعداد</button>
        </form>
      ) : (
        <form onSubmit={enable} className="form">
          <p>افتح تطبيق المصادقة وامسح هذا الباركود:</p>
          <div className="twofa-qr"><QrCode value={setup.otpAuthUri} label="باركود إضافة الحساب في تطبيق المصادقة" /></div>
          <p>أو أدخل المفتاح يدويًا (يُعرض مرة واحدة، لا تشاركه):</p>
          <p><code dir="ltr">{setup.sharedKey}</code></p>
          <OtpInput value={code} onChange={setCode} label="الرمز الظاهر في التطبيق" />
          <ErrorNote error={error} />
          <button className="primary" disabled={busy || code.length !== OTP_LENGTH}>تأكيد وتفعيل</button>
        </form>
      )}
    </Page>
  );
}
