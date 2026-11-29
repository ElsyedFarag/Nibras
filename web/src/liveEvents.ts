/** حدث نافذة يُطلق عند وصول تنبيه فوري من الخادم (أو عند عودة الاتصال: resync). لا يحمل بيانات؛ الصفحات تعيد جلب ما يخصها. */
export const LIVE_EVENT = "nibras:live";
export interface LiveDetail { type: "notification" | "booking" | "message" | "admin" | "resync"; bookingId?: string | null }
export const emitLive = (d: LiveDetail) => window.dispatchEvent(new CustomEvent<LiveDetail>(LIVE_EVENT, { detail: d }));
