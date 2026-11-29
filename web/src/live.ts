import { HttpTransportType, HubConnectionBuilder, LogLevel, type HubConnection } from "@microsoft/signalr";
import { getAccessToken, refreshSession } from "./api";
import { emitLive, type LiveDetail } from "./liveEvents";

/**
 * اتصال التحديث الفوري بالخادم. يعيد الاتصال تلقائيًا، ومع كل عودة يُطلق resync فتعيد الصفحات جلب بياناتها
 * (قد يفوت العميل أحداثًا أثناء الانقطاع). إن انتهت صلاحية الرمز يجدّده قبل إعادة المحاولة.
 * أي فشل هنا صامت: التطبيق يعمل بالاستطلاع الدوري كاحتياط.
 */
export function startLive(): () => void {
  let stopped = false;
  let conn: HubConnection | null = null;
  let retry: number | undefined;

  const connect = async () => {
    if (stopped) return;
    if (!getAccessToken()) await refreshSession();
    if (stopped || !getAccessToken()) { schedule(15000); return; }
    const c = new HubConnectionBuilder()
      .withUrl("/hubs/live", {
        accessTokenFactory: () => getAccessToken() ?? "",
        // WebSockets أولًا ثم ينزل تلقائيًا إلى SSE/Long Polling إن لم تدعمها الاستضافة
        transport: HttpTransportType.WebSockets | HttpTransportType.ServerSentEvents | HttpTransportType.LongPolling
      })
      .withAutomaticReconnect([0, 2000, 5000, 10000, 30000])
      .configureLogging(LogLevel.None)
      .build();
    c.on("live", (d: LiveDetail) => { if (d?.type) emitLive(d); });
    c.onreconnected(() => emitLive({ type: "resync" }));
    c.onclose(async () => {
      if (stopped) return;
      await refreshSession(); // الرمز القديم قد يكون سبب الإغلاق
      schedule(3000);
    });
    conn = c;
    try { await c.start(); emitLive({ type: "resync" }); }
    catch { conn = null; await refreshSession(); schedule(10000); }
  };

  const schedule = (ms: number) => { if (!stopped) retry = window.setTimeout(() => void connect(), ms); };

  void connect();
  return () => { stopped = true; window.clearTimeout(retry); void conn?.stop(); conn = null; };
}
