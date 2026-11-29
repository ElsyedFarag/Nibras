/**
 * قياس مجهول لقمع الاستخدام. لا معرّف مستخدم ولا كوكي: يُرسَل اسم الحدث فقط، مرة واحدة لكل جلسة متصفح،
 * فيزيد الخادم عدّادًا يوميًا. يُحترم «عدم التتبع» (DNT / Global Privacy Control)، ولا يُرسَل من صفحات الإدارة.
 */
export type FunnelEvent = "visit" | "search" | "teacher_view" | "booking_start";

const memory = new Set<string>(); // احتياط إن تعذّر sessionStorage
const isTest = () => import.meta.env.MODE === "test";

function optedOut(): boolean {
  const n = navigator as Navigator & { globalPrivacyControl?: boolean };
  return n.doNotTrack === "1" || (window as unknown as { doNotTrack?: string }).doNotTrack === "1" || n.globalPrivacyControl === true;
}

export function track(event: FunnelEvent, opts: { force?: boolean } = {}): void {
  try {
    if (isTest() && !opts.force) return;
    if (typeof window === "undefined" || optedOut()) return;
    if (window.location.pathname.startsWith("/admin")) return;
    const key = `nibras.t.${event}`;
    let seen = memory.has(key);
    if (!seen) {
      try { seen = sessionStorage.getItem(key) === "1"; if (!seen) sessionStorage.setItem(key, "1"); } catch { /* التخزين اختياري */ }
    }
    if (seen) return;
    memory.add(key);
    void fetch("/api/v1/analytics/event", {
      method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ event }), keepalive: true
    }).catch(() => undefined);
  } catch { /* القياس لا يكسر التطبيق أبدًا */ }
}

export const _resetTrackingForTests = () => { memory.clear(); try { sessionStorage.clear(); } catch { /* */ } };
