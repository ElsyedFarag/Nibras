import { useEffect, useState } from "react";

/** تثبيت التطبيق (PWA): زر مباشر حيث يدعمه المتصفح، وتلميح لمستخدمي iOS (سفاري لا يوفر زرًا برمجيًا). */
interface InstallEvent extends Event { prompt(): Promise<void>; userChoice: Promise<{ outcome: "accepted" | "dismissed" }> }

const DISMISS_KEY = "nibras.install.dismissedAt";
const DISMISS_DAYS = 30;

let deferred: InstallEvent | null = null;
const listeners = new Set<() => void>();
const notify = () => listeners.forEach(l => l());

export function initInstall(): void {
  if (typeof window === "undefined") return;
  window.addEventListener("beforeinstallprompt", e => { e.preventDefault(); deferred = e as InstallEvent; notify(); });
  window.addEventListener("appinstalled", () => { deferred = null; notify(); });
}

export const isStandalone = (): boolean =>
  typeof window !== "undefined" &&
  (window.matchMedia?.("(display-mode: standalone)").matches || (navigator as unknown as { standalone?: boolean }).standalone === true);

export const isIosSafari = (ua = typeof navigator === "undefined" ? "" : navigator.userAgent): boolean =>
  /iphone|ipad|ipod/i.test(ua) && /safari/i.test(ua) && !/crios|fxios|edgios|opios/i.test(ua);

export async function promptInstall(): Promise<"accepted" | "dismissed" | "unavailable"> {
  if (!deferred) return "unavailable";
  const e = deferred; deferred = null; notify();
  await e.prompt();
  return (await e.userChoice).outcome;
}

function recentlyDismissed(): boolean {
  try {
    const t = Number(localStorage.getItem(DISMISS_KEY));
    return !!t && Date.now() - t < DISMISS_DAYS * 86_400_000;
  } catch { return false; }
}
function rememberDismiss() { try { localStorage.setItem(DISMISS_KEY, String(Date.now())); } catch { /* التخزين اختياري */ } }

export function InstallPrompt() {
  const [, force] = useState(0);
  const [hidden, setHidden] = useState(recentlyDismissed);
  useEffect(() => { const l = () => force(n => n + 1); listeners.add(l); return () => { listeners.delete(l); }; }, []);

  if (hidden || isStandalone()) return null;
  const canInstall = deferred !== null;
  const ios = isIosSafari();
  if (!canInstall && !ios) return null;

  const close = () => { rememberDismiss(); setHidden(true); };
  return (
    <aside className="install-prompt" aria-label="تثبيت التطبيق">
      <span aria-hidden="true">📲</span>
      {canInstall
        ? <><p>ثبّت نبراس على جهازك لفتحه بنقرة واحدة واستلام التنبيهات.</p>
            <button className="primary" onClick={async () => { if ((await promptInstall()) !== "unavailable") close(); }}>تثبيت</button></>
        : <p>للتثبيت على الآيفون: اضغط زر المشاركة ثم «إضافة إلى الشاشة الرئيسية».</p>}
      <button type="button" className="btn-link" onClick={close} aria-label="إخفاء">لاحقًا</button>
    </aside>
  );
}
