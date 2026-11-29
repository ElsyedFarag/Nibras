import type { LoginResponse } from "./types";

export interface ApiErrorItem { code: string; message: string; field?: string | null }

/** الشكل الموحد للأخطاء من الخادم: statusCode/message/errors[]/traceId. */
export class ApiError extends Error {
  constructor(public status: number, message: string, public items: ApiErrorItem[] = [], public traceId?: string, public retryAfter?: number) {
    super(message);
  }
  get code(): string | undefined { return this.items[0]?.code; }
  fieldMessage(field: string): string | undefined { return this.items.find(i => i.field === field)?.message; }
}

let accessToken: string | null = null;
let onSessionLost: (() => void) | null = null;
let refreshing: Promise<LoginResponse | null> | null = null;

export const setAccessToken = (t: string | null) => { accessToken = t; };
export const getAccessToken = () => accessToken;
export const setSessionLostHandler = (h: (() => void) | null) => { onSessionLost = h; };

const CLIENT_HEADER = { "X-Nibras-Client": "web" };

/** رسالة بحسب رمز الحالة حين لا يحمل الرد جسمًا مقروءًا (مثل رفض الصلاحية أو خطأ البوابة). */
export function statusMessage(status: number): string {
  if (status === 401) return "انتهت جلستك. سجّل الدخول من جديد.";
  if (status === 403) return "لا تملك صلاحية تنفيذ هذا الإجراء.";
  if (status === 404) return "لم يُعثر على المطلوب. قد يكون حُذف.";
  if (status === 413) return "الملف أكبر من الحجم المسموح.";
  if (status === 429) return "محاولات كثيرة. انتظر قليلًا ثم أعد المحاولة.";
  if (status >= 500) return "الخدمة غير متاحة الآن. حاول بعد قليل.";
  return "تعذّر إتمام الطلب. حاول مرة أخرى.";
}
export const NETWORK_MESSAGE = "تعذّر الاتصال بالخادم. تحقق من اتصالك بالإنترنت ثم أعد المحاولة.";

/** ثوانٍ الانتظار من جسم الرد أو ترويسة Retry-After (429 فقط). */
function retryAfterOf(res: Response, body?: { retryAfterSeconds?: unknown }): number | undefined {
  if (res.status !== 429) return undefined;
  const n = Number(body?.retryAfterSeconds ?? res.headers?.get?.("Retry-After"));
  return Number.isFinite(n) && n > 0 ? Math.ceil(n) : undefined;
}

async function parseError(res: Response): Promise<ApiError> {
  try {
    const b = await res.json();
    return new ApiError(res.status, typeof b.message === "string" && b.message ? b.message : statusMessage(res.status), b.errors ?? [], b.traceId, retryAfterOf(res, b));
  } catch {
    return new ApiError(res.status, statusMessage(res.status), [], undefined, retryAfterOf(res));
  }
}

/** تجديد الجلسة بكوكي HttpOnly. طلب واحد متزامن مهما تعددت الاستدعاءات. */
export function refreshSession(): Promise<LoginResponse | null> {
  refreshing ??= (async () => {
    try {
      const res = await fetch("/api/v1/auth/refresh", { method: "POST", credentials: "include", headers: CLIENT_HEADER });
      if (!res.ok) { accessToken = null; return null; }
      const body = (await res.json()) as LoginResponse;
      accessToken = body.accessToken;
      return body;
    } catch { return null; }
    finally { setTimeout(() => { refreshing = null; }, 0); }
  })();
  return refreshing;
}

interface Opts { idempotencyKey?: string; anonymous?: boolean }

export async function api<T>(method: string, path: string, body?: unknown, opts: Opts = {}): Promise<T> {
  const send = () => {
    const headers: Record<string, string> = { ...CLIENT_HEADER };
    const isForm = typeof FormData !== "undefined" && body instanceof FormData;
    if (body !== undefined && !isForm) headers["Content-Type"] = "application/json";
    if (opts.idempotencyKey) headers["Idempotency-Key"] = opts.idempotencyKey;
    if (accessToken && !opts.anonymous) headers.Authorization = `Bearer ${accessToken}`;
    return fetch(`/api/v1${path}`, {
      method, headers, credentials: "include", body: body === undefined ? undefined : isForm ? (body as FormData) : JSON.stringify(body)
    });
  };

  const safeSend = async () => { try { return await send(); } catch { throw new ApiError(0, NETWORK_MESSAGE); } };
  let res = await safeSend();
  if (res.status === 401 && !opts.anonymous) {
    const renewed = await refreshSession();
    if (renewed) res = await safeSend();
    else { onSessionLost?.(); }
  }
  if (!res.ok) throw await parseError(res);
  if (res.status === 204) return undefined as T;
  const text = await res.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

export const get = <T,>(p: string) => api<T>("GET", p);
export const post = <T,>(p: string, b?: unknown, o?: Opts) => api<T>("POST", p, b ?? {}, o);
export const put = <T,>(p: string, b?: unknown) => api<T>("PUT", p, b ?? {});
export const del = <T,>(p: string) => api<T>("DELETE", p);

export const qs = (o: Record<string, string | number | boolean | undefined | null>) => {
  const p = new URLSearchParams();
  for (const [k, v] of Object.entries(o)) if (v !== undefined && v !== null && v !== "") p.set(k, String(v));
  const s = p.toString();
  return s ? `?${s}` : "";
};

/** تنزيل ملف محمي (مثل CSV): يحتاج ترويسة Bearer فلا يصلح رابط عادي. */
/** يجلب ملفًا يتطلب مصادقة (مثل صورتي) كـ Blob لعرضه عبر رابط محلي؛ <img> لا يرسل ترويسة Authorization. */
export async function fetchBlob(path: string): Promise<Blob> {
  const send = () => fetch(`/api/v1${path}`, { headers: { ...CLIENT_HEADER, ...(accessToken ? { Authorization: `Bearer ${accessToken}` } : {}) }, credentials: "include" });
  let res = await send();
  if (res.status === 401 && (await refreshSession())) res = await send();
  if (!res.ok) throw await parseError(res);
  return res.blob();
}

export async function download(path: string, filename: string): Promise<void> {
  const send = () => fetch(`/api/v1${path}`, { headers: { ...CLIENT_HEADER, ...(accessToken ? { Authorization: `Bearer ${accessToken}` } : {}) }, credentials: "include" });
  let res = await send();
  if (res.status === 401 && (await refreshSession())) res = await send();
  if (!res.ok) throw await parseError(res);
  const url = URL.createObjectURL(await res.blob());
  const a = document.createElement("a");
  a.href = url; a.download = filename;
  document.body.appendChild(a); a.click(); a.remove();
  URL.revokeObjectURL(url);
}
