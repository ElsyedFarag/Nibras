import { useEffect, useMemo, useState, type ReactNode } from "react";
import { Link, useLocation } from "react-router-dom";
import { get } from "./api";
import { useAuth } from "./auth";
import type { AnnouncementAudience, AnnouncementLevel, PublicAnnouncement } from "./types";

const isTest = () => (import.meta as unknown as { env?: { MODE?: string } }).env?.MODE === "test";

export const levelAr: Record<AnnouncementLevel, string> = { Info: "معلومة", Success: "خبر سار", Warning: "تنبيه", Promo: "عرض" };
export const audienceAr: Record<AnnouncementAudience, string> = {
  All: "الجميع", Guests: "الزوار غير المسجلين", Students: "الطلاب وأولياء الأمور", Teachers: "المدرسون", SignedIn: "كل من سجّل دخوله"
};

/** هل يناسب الإعلان هذا المستخدم؟ (الإعلان عام لا سرّي؛ التصفية للعرض فقط.) */
export function audienceMatches(a: AnnouncementAudience, user: { roles: string[] } | null): boolean {
  if (a === "All") return true;
  if (!user) return a === "Guests";
  if (a === "Guests") return false;
  if (a === "SignedIn") return true;
  const teacher = user.roles.includes("Teacher");
  return a === "Teachers" ? teacher : !teacher; // Students: الطلاب وأولياء الأمور وغيرهم من العملاء
}

/** رابط داخلي يستخدم Link، وخارجي https يُفتح في تبويب جديد. أي شيء آخر لا يُعرض رابطًا. */
export function safeHref(url: string | null): { kind: "internal" | "external"; href: string } | null {
  if (!url) return null;
  const u = url.trim();
  if (u.startsWith("/") && !u.startsWith("//") && !u.includes("\\")) return { kind: "internal", href: u };
  try { return new URL(u).protocol === "https:" ? { kind: "external", href: u } : null; } catch { return null; }
}

const dismissKey = (a: { id: string; updatedAtUtc: string }) => `nibras.ann.${a.id}.${a.updatedAtUtc}`;
const readDismissed = (a: { id: string; updatedAtUtc: string }) => { try { return localStorage.getItem(dismissKey(a)) === "1"; } catch { return false; } };
const writeDismissed = (a: { id: string; updatedAtUtc: string }) => { try { localStorage.setItem(dismissKey(a), "1"); } catch { /* اختياري */ } };

const Icon = ({ level }: { level: AnnouncementLevel }) => {
  const d = level === "Success" ? "M9 16.2 4.8 12l-1.4 1.4L9 19 21 7l-1.4-1.4L9 16.2Z"
    : level === "Warning" ? "M1 21h22L12 2 1 21Zm12-3h-2v-2h2v2Zm0-4h-2v-4h2v4Z"
    : level === "Promo" ? "m12 2 2.9 6.6 7.1.6-5.4 4.7 1.6 7-6.2-3.7-6.2 3.7 1.6-7L2 9.2l7.1-.6L12 2Z"
    : "M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20Zm1 15h-2v-6h2v6Zm0-8h-2V7h2v2Z";
  return <svg viewBox="0 0 24 24" aria-hidden="true" fill="currentColor"><path d={d} /></svg>;
};

type Shown = Pick<PublicAnnouncement, "title" | "body" | "level" | "linkUrl" | "linkLabel" | "dismissible">;

/** شريط إعلان واحد بعرض الصفحة (يُستخدم في الموقع وفي معاينة الإدارة). */
export function AnnouncementCard({ a, onClose, preview = false, pager }: { a: Shown; onClose?: () => void; preview?: boolean; pager?: ReactNode }) {
  const link = safeHref(a.linkUrl);
  let action: ReactNode = null;
  if (link && a.linkLabel) {
    action = link.kind === "internal"
      ? <Link className="annbar-cta" to={link.href}>{a.linkLabel}<Arrow /></Link>
      : <a className="annbar-cta" href={link.href} target="_blank" rel="noopener noreferrer">{a.linkLabel}<Arrow /></a>;
  }
  return (
    <div className={`annbar annbar-${a.level.toLowerCase()}`}>
      <div className="annbar-in">
        <span className="annbar-ic"><Icon level={a.level} /></span>
        <p className="annbar-tx"><strong>{a.title}</strong><span>{a.body}</span></p>
        {action}
        {pager}
        {a.dismissible && !preview && (
          <button type="button" className="annbar-x" aria-label={`إخفاء الإعلان: ${a.title}`} onClick={onClose}>
            <svg viewBox="0 0 24 24" aria-hidden="true" fill="currentColor"><path d="M18.3 5.7 12 12l6.3 6.3-1.4 1.4L10.6 13.4 4.3 19.7 2.9 18.3 9.2 12 2.9 5.7 4.3 4.3l6.3 6.3 6.3-6.3 1.4 1.4Z" /></svg>
          </button>
        )}
      </div>
    </div>
  );
}

const Arrow = () => <svg viewBox="0 0 24 24" aria-hidden="true" fill="currentColor" className="annbar-arrow"><path d="m14 5-1.4 1.4 4.6 4.6H3v2h14.2l-4.6 4.6L14 19l7-7-7-7Z" transform="scale(-1 1) translate(-24 0)" /></svg>;

const ROTATE_MS = 7000;
const MAX_SHOWN = 5;

/** شريط الإعلانات أعلى الصفحة: إعلان واحد في كل مرة بعرض كامل، وتدوير تلقائي عند تعدّد الإعلانات (يتوقف بالمرور أو التركيز أو تقليل الحركة).
 *  لا يُجلب في الاختبارات ولا يظهر في صفحات الإدارة، ويفشل بصمت دون إزعاج المستخدم. */
export function AnnouncementBanner({ enabled = !isTest(), items }: { enabled?: boolean; items?: PublicAnnouncement[] }) {
  const { user } = useAuth();
  const { pathname } = useLocation();
  const [all, setAll] = useState<PublicAnnouncement[]>(items ?? []);
  const [gone, setGone] = useState<Set<string>>(new Set());
  const [index, setIndex] = useState(0);
  const [paused, setPaused] = useState(false);

  useEffect(() => {
    if (!enabled || items) return;
    let live = true;
    get<PublicAnnouncement[]>("/announcements").then(r => { if (live) setAll(r); }).catch(() => undefined);
    return () => { live = false; };
  }, [enabled, items]);

  const shown = useMemo(
    () => all.filter(a => audienceMatches(a.audience, user) && !gone.has(a.id) && !(a.dismissible && readDismissed(a))).slice(0, MAX_SHOWN),
    [all, user, gone]
  );
  const count = shown.length;
  const current = count ? shown[index % count] : null;

  useEffect(() => {
    if (count < 2 || paused) return;
    if (typeof window !== "undefined" && window.matchMedia?.("(prefers-reduced-motion: reduce)").matches) return;
    const t = setInterval(() => setIndex(i => (i + 1) % count), ROTATE_MS);
    return () => clearInterval(t);
  }, [count, paused]);

  if (pathname.startsWith("/admin") || !current) return null;
  const at = index % count;
  const go = (d: number) => setIndex((at + d + count) % count);

  const pager = count > 1 ? (
    <div className="annbar-pg" role="group" aria-label="التنقل بين الإعلانات">
      <button type="button" aria-label="الإعلان السابق" onClick={() => go(-1)}><svg viewBox="0 0 24 24" aria-hidden="true" fill="currentColor"><path d="M8.6 7.4 10 6l6 6-6 6-1.4-1.4 4.6-4.6z" /></svg></button>
      <span aria-live="off">{at + 1} من {count}</span>
      <button type="button" aria-label="الإعلان التالي" onClick={() => go(1)}><svg viewBox="0 0 24 24" aria-hidden="true" fill="currentColor"><path d="M15.4 7.4 14 6l-6 6 6 6 1.4-1.4L10.8 12z" /></svg></button>
    </div>
  ) : null;

  return (
    <section className="annbar-wrap" aria-label="إعلانات المنصة" role="region" aria-live="polite"
      onMouseEnter={() => setPaused(true)} onMouseLeave={() => setPaused(false)} onFocus={() => setPaused(true)} onBlur={() => setPaused(false)}>
      <AnnouncementCard key={current.id} a={current} pager={pager}
        onClose={() => { writeDismissed(current); setGone(s => new Set(s).add(current.id)); setIndex(0); }} />
    </section>
  );
}
