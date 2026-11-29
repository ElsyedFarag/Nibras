import { useEffect, useMemo, useState, type FormEvent } from "react";
import { useNavigate } from "react-router-dom";
import { get, post } from "./api";
import { useAuth } from "./auth";
import { useFeedback } from "./feedback";
import { OtpInput, OTP_LENGTH } from "./otp";
import { qrMatrix } from "./qr";
import { ErrorNote, StatusPill } from "./ui";
import type { UserSummary } from "./types";

const STAFF_ROLES = ["Admin", "Support", "Finance", "TeacherReviewer"];
/** حساب إداري: دور ثابت إداري أو صلاحيات دور مخصص (الخادم هو المرجع النهائي عبر /me/two-factor). */
const isStaffLike = (u: UserSummary | null) => !!u && (u.roles.some(r => STAFF_ROLES.includes(r)) || (u.permissions?.length ?? 0) > 0);

export interface TwoFactorStatus { isStaff: boolean; enabled: boolean; required: boolean; canDisable?: boolean }
interface Setup { sharedKey: string; otpAuthUri: string }

/** باركود QR كـ SVG (لا مكتبات ولا طلبات خارجية: الرابط يحوي السر فلا يغادر المتصفح أبدًا). */
export function QrCode({ value, label }: { value: string; label: string }) {
  const q = 4;
  const shape = useMemo(() => {
    try {
      const m = qrMatrix(value);
      let d = "";
      m.forEach((row, r) => {
        let c = 0;
        while (c < row.length) {
          if (!row[c]) { c++; continue; }
          let e = c; while (e < row.length && row[e]) e++;
          d += `M${c + q} ${r + q}h${e - c}v1h-${e - c}z`; c = e;
        }
      });
      return { size: m.length + 2 * q, d };
    } catch { return null; }
  }, [value]);
  if (!shape) return null;
  return (
    <svg className="qr" viewBox={`0 0 ${shape.size} ${shape.size}`} role="img" aria-label={label} shapeRendering="crispEdges">
      <rect width={shape.size} height={shape.size} fill="#fff" />
      <path d={shape.d} fill="#000" />
    </svg>
  );
}

const groupKey = (k: string) => k.replace(/\s+/g, "").replace(/(.{4})/g, "$1 ").trim();

/** إعداد الثنائية خطوة بخطوة: كلمة المرور → المفتاح والباركود → رمز التأكيد. بعد النجاح يُنهى الدخول ليعود بالرمز. */
export function TwoFactorEnroll({ onEnabled }: { onEnabled: () => void }) {
  const fb = useFeedback();
  const [password, setPassword] = useState("");
  // كلمة المرور تُعاد للخادم عند التأكيد (يتحقق منها في كل خطوة)؛ تبقى في الذاكرة فقط ولا تُخزَّن
  const [passwordKept, setPasswordKept] = useState("");
  const [setup, setSetup] = useState<Setup | null>(null);
  const [code, setCode] = useState("");
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);

  async function start(e: FormEvent) {
    e.preventDefault(); setBusy(true); setError(null);
    try { setSetup(await post<Setup>("/me/two-factor/setup", { password })); setPasswordKept(password); setPassword(""); }
    catch (err) { setError(err); } finally { setBusy(false); }
  }
  async function enable(e: FormEvent) {
    e.preventDefault(); setBusy(true); setError(null);
    try { await post("/me/two-factor/enable", { password: passwordKept, code: code.trim() }); setPasswordKept(""); onEnabled(); }
    catch (err) { setError(err); setCode(""); } finally { setBusy(false); }
  }
  if (!setup) {
    return (
      <form onSubmit={start} className="form twofa">
        <p className="hint">ستحتاج تطبيق مصادقة على جوالك (Google Authenticator أو Microsoft Authenticator أو Authy). أعد إدخال كلمة المرور للمتابعة.</p>
        <label>كلمة المرور
          <input type="password" value={password} onChange={e => setPassword(e.target.value)} autoComplete="current-password" required />
        </label>
        <ErrorNote error={error} />
        <button className="primary" disabled={busy || !password}>متابعة</button>
      </form>
    );
  }
  return (
    <form onSubmit={enable} className="form twofa">
      <ol className="twofa-steps">
        <li>افتح تطبيق المصادقة واختر «إضافة حساب» ثم <strong>امسح الباركود</strong>:</li>
      </ol>
      <div className="twofa-qr"><QrCode value={setup.otpAuthUri} label="باركود إضافة الحساب في تطبيق المصادقة" /></div>
      <p className="hint">أو أدخل المفتاح يدويًا (يُعرض مرة واحدة، لا تشاركه مع أحد):</p>
      <div className="twofa-keyrow">
        <code className="twofa-key" dir="ltr">{groupKey(setup.sharedKey)}</code>
        <button type="button" onClick={() => { void navigator.clipboard?.writeText(setup.sharedKey).then(() => fb.success("نُسخ المفتاح"), () => fb.error("تعذّر النسخ")); }}>نسخ</button>
      </div>
      <p>ثم أدخل الرمز المكوّن من 6 أرقام الظاهر في التطبيق:</p>
      <OtpInput value={code} onChange={setCode} label="الرمز الظاهر في التطبيق" autoFocus />
      <ErrorNote error={error} />
      <button className="primary" disabled={busy || code.length !== OTP_LENGTH}>تأكيد وتفعيل</button>
    </form>
  );
}

/** بعد التفعيل: إنهاء الجلسة الحالية ليعود المستخدم بالرمز (الرمز الحالي صُدر دون إثبات ثنائي). */
function useAfterEnabled() {
  const fb = useFeedback();
  const nav = useNavigate();
  const { logout } = useAuth();
  return async () => {
    fb.success("فُعّلت المصادقة الثنائية. سجّل الدخول من جديد وأدخل الرمز.");
    try { await logout(); } finally { nav("/login"); }
  };
}

/** إلغاء المصادقة الثنائية: كلمة المرور ورمز التطبيق معًا، فلا تكفي جلسة مسروقة وحدها. */
function TwoFactorDisable({ onDisabled, onCancel }: { onDisabled: () => void; onCancel: () => void }) {
  const [password, setPassword] = useState("");
  const [code, setCode] = useState("");
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);
  async function submit(e: FormEvent) {
    e.preventDefault(); setBusy(true); setError(null);
    try { await post("/me/two-factor/disable", { password, code: code.trim() }); onDisabled(); }
    catch (err) { setError(err); setCode(""); } finally { setBusy(false); }
  }
  return (
    <form onSubmit={submit} className="form twofa">
      <p className="hint">لإلغاء الحماية أدخل كلمة المرور والرمز الظاهر الآن في تطبيق المصادقة.</p>
      <label>كلمة المرور
        <input type="password" value={password} onChange={e => setPassword(e.target.value)} autoComplete="current-password" required />
      </label>
      <OtpInput value={code} onChange={setCode} label="الرمز الظاهر في التطبيق" />
      <ErrorNote error={error} />
      <div className="action-bar">
        <button className="danger" disabled={busy || !password || code.length !== OTP_LENGTH}>إلغاء المصادقة الثنائية</button>
        <button type="button" className="btn-link inline-action" onClick={onCancel}>تراجع</button>
      </div>
    </form>
  );
}

/** بطاقة «حسابي وأمانه»: تفعيل المصادقة الثنائية أو إلغاؤها لأي حساب (إلزامية للإدارة عند تفعيل الوضع الإلزامي). */
export function TwoFactorCard() {
  const { user } = useAuth();
  const fb = useFeedback();
  const [status, setStatus] = useState<TwoFactorStatus | null>(null);
  const [open, setOpen] = useState<"enable" | "disable" | null>(null);
  const afterEnabled = useAfterEnabled();
  const load = () => get<TwoFactorStatus>("/me/two-factor").then(setStatus).catch(() => undefined);
  useEffect(() => { if (user?.id) void load(); }, [user?.id]);
  if (!user || !status) return null;
  const canDisable = status.canDisable ?? (status.enabled && !status.required);
  return (
    <section className="card">
      <h2>المصادقة الثنائية <StatusPill tone={status.enabled ? "ok" : "warn"}>{status.enabled ? "مفعّلة" : "غير مفعّلة"}</StatusPill></h2>
      {status.enabled ? (
        open === "disable"
          ? <TwoFactorDisable onCancel={() => setOpen(null)} onDisabled={() => { setOpen(null); fb.success("أُلغيت المصادقة الثنائية."); void load(); }} />
          : <>
              <p className="hint">حسابك محمي برمز من تطبيق المصادقة عند كل دخول.{status.isStaff ? " لتغيير الجهاز اطلب من المدير إعادة التعيين." : ""}</p>
              {canDisable
                ? <button className="secondary" onClick={() => setOpen("disable")}>إلغاء المصادقة الثنائية</button>
                : <p className="hint">إلغاؤها غير متاح لأنها إلزامية لحسابات الإدارة.</p>}
            </>
      ) : open === "enable"
        ? <TwoFactorEnroll onEnabled={afterEnabled} />
        : <>
            <p className="hint">{status.required ? "التفعيل مطلوب لحسابات الإدارة." : status.isStaff ? "اختيارية لكنها موصى بها لحسابات الإدارة: تحميك حتى لو سُرقت كلمة المرور." : "اختيارية لكنها تحمي حسابك حتى لو سُرقت كلمة المرور: يُطلب رمز من تطبيق على جوالك عند كل دخول."}</p>
            <button className="primary" onClick={() => setOpen("enable")}>تفعيل المصادقة الثنائية</button>
          </>}
    </section>
  );
}

const laterKey = (id: string) => `nibras:2fa-later:${id}`;
const neverKey = (id: string) => `nibras:2fa-never:${id}`;
const read = (store: "session" | "local", key: string) => { try { return (store === "session" ? sessionStorage : localStorage).getItem(key) === "1"; } catch { return false; } };
const write = (store: "session" | "local", key: string) => { try { (store === "session" ? sessionStorage : localStorage).setItem(key, "1"); } catch { /* التخزين غير متاح */ } };

/**
 * نافذة تظهر لحسابات الإدارة التي لم تفعّل الثنائية بعد تسجيل الدخول: دعوة قصيرة ثم الإعداد بالمفتاح والباركود.
 * «لاحقًا» تخفيها لهذه الجلسة، و«لا تذكّرني» تخفيها على هذا المتصفح.
 */
export function TwoFactorPrompt() {
  const { user } = useAuth();
  const [open, setOpen] = useState(false);
  const [mode, setMode] = useState<"invite" | "setup">("invite");
  const afterEnabled = useAfterEnabled();
  const id = user?.id;
  const staff = isStaffLike(user);

  useEffect(() => {
    setOpen(false); setMode("invite");
    if (!id || !staff || read("session", laterKey(id)) || read("local", neverKey(id))) return;
    let live = true;
    get<TwoFactorStatus>("/me/two-factor").then(s => { if (live && s.isStaff && !s.enabled && !s.required) setOpen(true); }).catch(() => undefined);
    return () => { live = false; };
  }, [id, staff]);

  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => { if (e.key === "Escape" && id) { write("session", laterKey(id)); setOpen(false); } };
    document.addEventListener("keydown", onKey);
    return () => document.removeEventListener("keydown", onKey);
  }, [open, id]);

  if (!open || !id) return null;
  const later = () => { write("session", laterKey(id)); setOpen(false); };
  const never = () => { write("local", neverKey(id)); setOpen(false); };
  return (
    <div className="modal-back">
      <div className="modal wide m-info" role="dialog" aria-modal="true" aria-labelledby="twofa-title">
        {mode === "invite" ? (
          <>
            <span className="modal-icon" aria-hidden="true">
              <svg viewBox="0 0 24 24"><path d="M12 3 5 6v5c0 4.5 3 8.3 7 10 4-1.7 7-5.5 7-10V6l-7-3Z" /><path d="m9 12 2 2 4-4" /></svg>
            </span>
            <h2 id="twofa-title">عزّز أمان حسابك</h2>
            <div className="modal-msg">
              <p>حسابك يملك صلاحيات إدارية. فعّل <strong>المصادقة الثنائية</strong> ليُطلب رمز من تطبيق على جوالك عند كل دخول.</p>
              <p>التفعيل <strong>اختياري</strong> ويستغرق دقيقة، ويمكنك فعله لاحقًا من «حسابي وأمانه».</p>
            </div>
            <div className="modal-actions">
              <button type="button" onClick={later}>لاحقًا</button>
              <button type="button" className="primary" autoFocus onClick={() => setMode("setup")}>تفعيل الآن</button>
            </div>
            <p className="twofa-never"><button type="button" className="link" onClick={never}>لا تذكّرني مجددًا على هذا المتصفح</button></p>
          </>
        ) : (
          <>
            <h2 id="twofa-title">تفعيل المصادقة الثنائية</h2>
            <TwoFactorEnroll onEnabled={afterEnabled} />
            <p className="twofa-never"><button type="button" className="link" onClick={later}>إلغاء والعودة لاحقًا</button></p>
          </>
        )}
      </div>
    </div>
  );
}
