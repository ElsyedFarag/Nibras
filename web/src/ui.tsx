import { useEffect, useRef, useState, type ReactNode } from "react";
import { ApiError } from "./api";
import { LIVE_EVENT, type LiveDetail } from "./liveEvents";
import { errorText, fieldAr } from "./labels";
import { useSeo } from "./seo";

/** نص الخطأ المعروض للمستخدم (تنبيه منبثق أو سطر مختصر). */
export function errorMessage(error: unknown): string {
  const e = error as ApiError;
  const msg = e instanceof ApiError ? errorText(e.code, e.message) : "تعذر إتمام الطلب.";
  if (e instanceof ApiError && e.status === 400) {
    const first = e.items.find(i => i.message);
    if (first) return (first.field ? `${fieldAr[first.field] ?? first.field}: ` : "") + first.message;
  }
  return msg;
}

export function ErrorNote({ error }: { error: unknown }) {
  const ref = useRef<HTMLDivElement>(null);
  // الخطأ يظهر عند أسفل نموذج طويل فيبقى خارج النافذة: نمرّره إلى منتصف الشاشة عند ظهوره أو تغيّره
  useEffect(() => {
    const el = ref.current;
    if (error && el && typeof el.scrollIntoView === "function") el.scrollIntoView({ block: "center", behavior: "smooth" });
  }, [error]);
  if (!error) return null;
  const e = error as ApiError;
  const msg = e instanceof ApiError ? errorText(e.code, e.message) : "تعذر إتمام الطلب.";
  // أخطاء التحقق (400): نعرض كل حقل مرفوض وسببه بدل العبارة العامة
  const details = e instanceof ApiError && e.status === 400
    ? e.items.filter(i => i.message).map(i => (i.field ? `${fieldAr[i.field] ?? i.field}: ` : "") + i.message)
    : [];
  return (
    <div role="alert" className="error" ref={ref}>
      <p>{msg}</p>
      {details.length > 0 && <ul>{details.map(d => <li key={d}>{d}</li>)}</ul>}
    </div>
  );
}

/** يحمّل بيانات ويعرض حالة التحميل/الخطأ/الفراغ بنص موجَّه. */
/**
 * تحميل بيانات صفحة. مع `live` تُعاد القراءة بصمت (دون وميض التحميل) كلما وصل تنبيه فوري من الخادم؛
 * `live: true` لكل الأنواع، أو قائمة أنواع محددة (notification/booking/message). وعند عودة الاتصال (resync) تُعاد دائمًا.
 */
export function useLoad<T>(fn: () => Promise<T>, deps: unknown[], opts?: { live?: boolean | LiveDetail["type"][] }) {
  const [data, setData] = useState<T | null>(null);
  const [error, setError] = useState<unknown>(null);
  const [loading, setLoading] = useState(true);
  const [tick, setTick] = useState(0);
  const silent = useRef(false);
  useEffect(() => {
    let live = true;
    if (!silent.current) setLoading(true);
    silent.current = false;
    fn().then(d => { if (live) { setData(d); setError(null); } })
      .catch(e => { if (live) setError(e); })
      .finally(() => { if (live) setLoading(false); });
    return () => { live = false; };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [...deps, tick]);

  const liveOpt = opts?.live;
  const liveKey = Array.isArray(liveOpt) ? liveOpt.join(",") : String(!!liveOpt);
  useEffect(() => {
    if (!liveOpt) return;
    const types = Array.isArray(liveOpt) ? liveOpt : null;
    let timer: number | undefined;
    const onLive = (e: Event) => {
      const t = (e as CustomEvent<LiveDetail>).detail?.type;
      if (types && t !== "resync" && !types.includes(t)) return;
      window.clearTimeout(timer); // دمج الأحداث المتلاحقة في قراءة واحدة
      timer = window.setTimeout(() => { silent.current = true; setTick(x => x + 1); }, 300);
    };
    window.addEventListener(LIVE_EVENT, onLive);
    return () => { window.removeEventListener(LIVE_EVENT, onLive); window.clearTimeout(timer); };
  }, [liveKey]); // eslint-disable-line react-hooks/exhaustive-deps
  return { data, error, loading, reload: () => setTick(t => t + 1) };
}

/** عنوان الصفحة؛ `lead` سطر شرح قصير تحته، و`actions` أزرار في طرف الترويسة. بدونهما يبقى العنوان وحده. */
export function Page({ title, children, narrow = false, lead, actions, className }: {
  title: string; children: ReactNode; narrow?: boolean; lead?: string; actions?: ReactNode; className?: string;
}) {
  // عنوان التبويب في المتصفح يطابق الصفحة (يفيد التنقل بين التبويبات وقارئات الشاشة)
  useSeo({ title: `${title} — نبراس`, description: lead });
  return (
    <section className={["page", narrow && "narrow", className].filter(Boolean).join(" ")}>
      {lead || actions
        ? <header className="page-head"><div><h1>{title}</h1>{lead && <p className="lead">{lead}</p>}</div>{actions && <div className="page-actions">{actions}</div>}</header>
        : <h1>{title}</h1>}
      {children}
    </section>
  );
}
export const Empty = ({ children }: { children: ReactNode }) => <p className="empty">{children}</p>;
/** حالة تحميل هادئة بدل صفحة فارغة؛ تُقرأ للقارئات الصوتية. */
/** مؤشر تحميل أولي لنتيجة useLoad: يظهر فقط قبل وصول أي بيانات (وليس عند إعادة التحميل). */
export const Busy = ({ load, label = "جارٍ التحميل…" }: { load: { loading: boolean; data: unknown; error: unknown }; label?: string }) =>
  load.loading && load.data == null && !load.error ? <div aria-busy="true"><p className="loading">{label}</p><Skeleton /></div> : null;
/** هيكل رمادي متحرك يوحي بشكل المحتوى القادم (لمسة بصرية فقط). */
export const Skeleton = ({ rows = 3 }: { rows?: number }) =>
  <div className="skeleton" aria-hidden="true">{Array.from({ length: rows }, (_, i) => <span key={i} />)}</div>;
export const Loading = ({ label = "جارٍ التحميل…" }: { label?: string }) => <div><p className="loading" role="status">{label}</p><Skeleton /></div>;

/** شارة حالة موحدة: tone = ok (مكتمل) | warn (ينتظر) | bad (مشكلة) | بدون (محايد). */
export const StatusPill = ({ tone, children }: { tone?: "ok" | "warn" | "bad"; children: ReactNode }) =>
  <span className={tone ? `pill ${tone}` : "pill"}>{children}</span>;
/** لون الحالة الموحّد في كل صفحات الإدارة: أخضر للمنجز، أحمر للفاشل/المرفوض، عنبري للمعلّق. */
export const statusTone = (s: string): "ok" | "warn" | "bad" | undefined =>
  /^(Paid|Succeeded|Completed|Approved|Resolved|Closed|Active|Matched)$/.test(s) ? "ok"
  : /^(Failed|Rejected|Cancelled|Declined|Mismatch|Suspended)$/.test(s) ? "bad"
  : /^(Pending|PendingApproval|PendingReview|Processing|OnHold|Open|WaitingUser|InProgress|NeedsReview)$/.test(s) ? "warn" : undefined;
export const ticketTone = (s: string): "ok" | "warn" | undefined =>
  s === "Resolved" || s === "Closed" ? "ok" : s === "WaitingUser" || s === "Open" ? "warn" : undefined;
