import { useCallback, useEffect, useRef, useState } from "react";

// Cloudflare Turnstile. معطّل ما لم يُضبط VITE_TURNSTILE_SITE_KEY عند البناء (الخادم أيضًا معطّل افتراضيًا).
const SITE_KEY: string = ((import.meta as unknown as { env?: Record<string, string | undefined> }).env?.VITE_TURNSTILE_SITE_KEY ?? "").trim();
const SCRIPT = "https://challenges.cloudflare.com/turnstile/v0/api.js?render=explicit";

interface TurnstileApi {
  render(el: HTMLElement, opts: Record<string, unknown>): string;
  reset(id?: string): void;
  remove(id?: string): void;
}
declare global { interface Window { turnstile?: TurnstileApi } }

let loading: Promise<void> | null = null;
function loadScript(): Promise<void> {
  if (window.turnstile) return Promise.resolve();
  loading ??= new Promise<void>((res, rej) => {
    const s = document.createElement("script");
    s.src = SCRIPT; s.async = true; s.defer = true;
    s.onload = () => res();
    s.onerror = () => { loading = null; rej(new Error("captcha script failed")); };
    document.head.appendChild(s);
  });
  return loading;
}

export const captchaEnabled = SITE_KEY !== "";

/** يعيد الرمز الحالي (أو null) وعنصر الواجهة وreset لإعادة التحدي بعد كل إرسال. بلا مفتاح: لا يعرض شيئًا. */
export function useCaptcha() {
  const [token, setToken] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);
  const box = useRef<HTMLDivElement | null>(null);
  const id = useRef<string | undefined>(undefined);

  useEffect(() => {
    if (!captchaEnabled || !box.current) return;
    let dead = false;
    loadScript().then(() => {
      if (dead || !box.current || !window.turnstile) return;
      id.current = window.turnstile.render(box.current, {
        sitekey: SITE_KEY, language: "ar", theme: "auto",
        callback: (t: string) => { setToken(t); setFailed(false); },
        "expired-callback": () => setToken(null),
        "error-callback": () => { setToken(null); setFailed(true); }
      });
    }).catch(() => setFailed(true));
    return () => { dead = true; if (id.current && window.turnstile) window.turnstile.remove(id.current); id.current = undefined; };
  }, []);

  const reset = useCallback(() => {
    setToken(null);
    if (id.current && window.turnstile) window.turnstile.reset(id.current);
  }, []);

  const widget = captchaEnabled
    ? <div className="captcha" aria-label="التحقق من أنك لست روبوتًا">
        <div ref={box} />
        {failed && <small className="error">تعذّر تحميل اختبار التحقق. حدّث الصفحة وأعد المحاولة.</small>}
      </div>
    : null;

  return { token, ready: !captchaEnabled || token !== null, widget, reset };
}
