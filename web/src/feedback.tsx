import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import type { KeyboardEvent as ReactKeyboardEvent } from "react";
import { playSound, setSoundEnabled, soundEnabled, unlockAudioOnFirstGesture, type SoundKind } from "./sound";

// ───────────── التنبيهات المنبثقة (Toast) ونوافذ التأكيد (على نمط SweetAlert) ─────────────

export type ToastKind = "success" | "error" | "info" | "warning";
export interface ToastOptions { title?: string; duration?: number; silent?: boolean }
interface ToastItem { id: number; kind: ToastKind; message: string; title?: string; duration: number }

export interface ConfirmOptions {
  title: string;
  message?: ReactNode;
  confirmText?: string;
  cancelText?: string;
  /** danger: إجراء هدّام (الإلغاء هو الافتراضي المركَّز). */
  tone?: "danger" | "warning" | "info";
  /** نافذة إعلام بزر واحد. */
  alertOnly?: boolean;
}

interface Feedback {
  success: (message: string, o?: ToastOptions) => void;
  error: (message: string, o?: ToastOptions) => void;
  info: (message: string, o?: ToastOptions) => void;
  warning: (message: string, o?: ToastOptions) => void;
  confirm: (o: ConfirmOptions) => Promise<boolean>;
  soundOn: boolean;
  setSoundOn: (on: boolean) => void;
  /** صوت إشعار جديد (للمراقبة الخلفية). */
  ding: () => void;
}

// بلا مزوّد (الاختبارات والصفحات المعزولة): لا شيء يظهر، والتأكيد يُجاب بنعم حتى لا يتعطل المسار.
const noop: Feedback = {
  success() {}, error() {}, info() {}, warning() {},
  confirm: () => Promise.resolve(true), soundOn: false, setSoundOn() {}, ding() {}
};
const Ctx = createContext<Feedback>(noop);
export const useFeedback = () => useContext(Ctx);
export const useToast = () => useContext(Ctx);

const ICON: Record<ToastKind, ReactNode> = {
  success: <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="10" /><path d="m7.5 12.5 3 3 6-6.5" /></svg>,
  error: <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="10" /><path d="m9 9 6 6m0-6-6 6" /></svg>,
  warning: <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 3.5 2.8 19.5h18.4L12 3.5Z" /><path d="M12 10v4.5m0 2.6v.01" /></svg>,
  info: <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="10" /><path d="M12 11v6m0-9.5v.01" /></svg>
};

const MAX_TOASTS = 4;

function ToastView({ t, onClose }: { t: ToastItem; onClose: (id: number) => void }) {
  const [paused, setPaused] = useState(false);
  const left = useRef(t.duration);
  const started = useRef(0);
  useEffect(() => {
    if (paused) return;
    started.current = Date.now();
    const h = window.setTimeout(() => onClose(t.id), left.current);
    return () => { window.clearTimeout(h); left.current -= Date.now() - started.current; };
  }, [paused, t.id, onClose]);

  return (
    <div className={`toast t-${t.kind}`} role={t.kind === "error" ? "alert" : "status"}
      onMouseEnter={() => setPaused(true)} onMouseLeave={() => setPaused(false)}>
      <span className="toast-icon">{ICON[t.kind]}</span>
      <div className="toast-body">
        {t.title && <strong>{t.title}</strong>}
        <p>{t.message}</p>
      </div>
      <button type="button" className="toast-x" aria-label="إغلاق التنبيه" onClick={() => onClose(t.id)}>×</button>
      <span className="toast-bar" style={{ animationDuration: `${t.duration}ms`, animationPlayState: paused ? "paused" : "running" }} />
    </div>
  );
}

interface Pending extends ConfirmOptions { resolve: (v: boolean) => void }

function ConfirmDialog({ p, onDone }: { p: Pending; onDone: (v: boolean) => void }) {
  const okRef = useRef<HTMLButtonElement>(null);
  const cancelRef = useRef<HTMLButtonElement>(null);
  const tone = p.tone ?? "info";

  useEffect(() => {
    const before = document.activeElement as HTMLElement | null;
    (tone === "danger" && !p.alertOnly ? cancelRef.current : okRef.current)?.focus();
    document.body.classList.add("modal-open");
    return () => { document.body.classList.remove("modal-open"); before?.focus?.(); };
  }, [tone, p.alertOnly]);

  function onKey(e: ReactKeyboardEvent) {
    if (e.key === "Escape") { e.stopPropagation(); onDone(false); return; }
    if (e.key !== "Tab") return;
    const els = [cancelRef.current, okRef.current].filter(Boolean) as HTMLElement[];
    if (els.length < 2) { e.preventDefault(); return; }
    const i = els.indexOf(document.activeElement as HTMLElement);
    e.preventDefault();
    els[(i + (e.shiftKey ? els.length - 1 : 1)) % els.length].focus();
  }

  const icon = tone === "danger" ? ICON.error : tone === "warning" ? ICON.warning : ICON.info;
  return (
    <div className="modal-back" onMouseDown={e => { if (e.target === e.currentTarget) onDone(false); }}>
      <div className={`modal m-${tone}`} role="alertdialog" aria-modal="true" aria-labelledby="modal-title"
        aria-describedby={p.message ? "modal-msg" : undefined} onKeyDown={onKey}>
        <span className="modal-icon">{icon}</span>
        <h2 id="modal-title">{p.title}</h2>
        {p.message && <div id="modal-msg" className="modal-msg">{p.message}</div>}
        <div className="modal-actions">
          {!p.alertOnly && <button ref={cancelRef} type="button" onClick={() => onDone(false)}>{p.cancelText ?? "تراجع"}</button>}
          <button ref={okRef} type="button" className={tone === "danger" ? "danger" : "primary"} onClick={() => onDone(true)}>
            {p.confirmText ?? (p.alertOnly ? "حسنًا" : "تأكيد")}
          </button>
        </div>
      </div>
    </div>
  );
}

export function FeedbackProvider({ children }: { children: ReactNode }) {
  const [toasts, setToasts] = useState<ToastItem[]>([]);
  const [pending, setPending] = useState<Pending | null>(null);
  const [soundOn, setSoundOnState] = useState(soundEnabled);
  const seq = useRef(0);

  useEffect(() => { unlockAudioOnFirstGesture(); }, []);

  const close = useCallback((id: number) => setToasts(l => l.filter(t => t.id !== id)), []);

  const push = useCallback((kind: ToastKind, message: string, o?: ToastOptions) => {
    const id = ++seq.current;
    const duration = o?.duration ?? (kind === "error" ? 7000 : kind === "warning" ? 6000 : 4500);
    setToasts(l => [...l.filter(t => !(t.kind === kind && t.message === message)), { id, kind, message, title: o?.title, duration }].slice(-MAX_TOASTS));
    if (!o?.silent) playSound(kind);
  }, []);

  const confirm = useCallback((o: ConfirmOptions) => new Promise<boolean>(resolve => {
    playSound(o.tone === "danger" ? "warning" : "confirm");
    setPending(prev => { prev?.resolve(false); return { ...o, resolve }; });
  }), []);

  const finish = useCallback((v: boolean) => {
    setPending(p => { p?.resolve(v); return null; });
  }, []);

  const value = useMemo<Feedback>(() => ({
    success: (m, o) => push("success", m, o),
    error: (m, o) => push("error", m, o),
    info: (m, o) => push("info", m, o),
    warning: (m, o) => push("warning", m, o),
    confirm,
    soundOn,
    setSoundOn: on => { setSoundEnabled(on); setSoundOnState(on); if (on) playSound("confirm"); },
    ding: () => playSound("notify" as SoundKind)
  }), [push, confirm, soundOn]);

  return (
    <Ctx.Provider value={value}>
      {children}
      <div className="toasts" aria-label="التنبيهات">
        {toasts.map(t => <ToastView key={t.id} t={t} onClose={close} />)}
      </div>
      {pending && <ConfirmDialog p={pending} onDone={finish} />}
    </Ctx.Provider>
  );
}
