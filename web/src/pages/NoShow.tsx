import { useState } from "react";
import { post } from "../api";
import type { Booking } from "../types";
import { errorMessage } from "../ui";
import { useFeedback } from "../feedback";

const WAIT_MS = 15 * 60_000;      // ينتظر الحاضر 15 دقيقة (القسم 5)
const REPORT_MS = 24 * 3_600_000; // ويُقبل البلاغ حتى 24 ساعة بعد النهاية
const LINK_MS = 2 * 3_600_000;    // يُغلق رابط الاجتماع بعد ساعتين من النهاية

/** هل يظهر زر الإبلاغ؟ الخادم هو الحكم النهائي؛ هذا فقط لإخفاء الزر خارج النافذة. */
export const canReportNoShow = (b: Pick<Booking, "status" | "startUtc" | "endUtc">, now = Date.now()) =>
  b.status === "Confirmed" && now >= Date.parse(b.startUtc) + WAIT_MS && now <= Date.parse(b.endUtc) + REPORT_MS;

/** إبلاغ عن عدم حضور الطرف الآخر (FR-LSN-06). بخطوة تأكيد لأن النتيجة المالية لا رجعة فيها. */
export function NoShowButton({ bookingId, reporter, onDone, mode, joined, endUtc }: {
  bookingId: string; reporter: "student" | "teacher"; onDone: () => void;
  /** من قائمة الحجوزات: الأونلاين يتطلب دخول المبلِّغ الغرفة أولًا ليثبت حضوره. */
  mode?: string; joined?: boolean; endUtc?: string;
}) {
  const fb = useFeedback();
  const [confirming, setConfirming] = useState(false);
  const [busy, setBusy] = useState(false);
  const absent = reporter === "teacher" ? "الطالب" : "المدرس";
  const outcome = reporter === "teacher"
    ? "ستُلغى الحصة بلا استرداد للطالب، ويُحتسب المبلغ لك."
    : "ستُلغى الحصة ويُسترد لك المبلغ كاملًا، ويراجع الدعم حالة المدرس.";

  const online = mode === "Online" && joined === false;
  const linkOpen = !endUtc || Date.now() <= Date.parse(endUtc) + LINK_MS;
  const escalates = online && !linkOpen; // لا إثبات دخول وأُغلق الرابط: يذهب البلاغ للدعم بدل الإلغاء التلقائي

  async function submit() {
    setBusy(true);
    try {
      const r = await post<{ escalated?: boolean; ticketReference?: string }>(`/bookings/${bookingId}/no-show`, { note: null });
      setConfirming(false);
      fb.success(r?.escalated ? `حُوّل البلاغ إلى الدعم للمراجعة (المرجع ${r.ticketReference}).` : "سُجّل البلاغ وسيراجعه الدعم.");
      onDone();
    }
    catch (e) { fb.error(errorMessage(e)); } finally { setBusy(false); }
  }

  if (online && linkOpen)
    return <p className="hint">ادخل غرفة الحصة أولًا ليثبت حضورك، ثم يظهر هنا زر الإبلاغ إن لم يحضر {absent}.</p>;
  if (!confirming) return <button onClick={() => setConfirming(true)}>{absent} لم يحضر</button>;
  return (
    <div className="notice">
      {escalates
        ? <p>لم يُسجَّل دخولك للغرفة قبل إغلاق الرابط، فلا يمكن الإلغاء تلقائيًا. سيُرسل البلاغ إلى الدعم ليراجع الحالة، ولن يتغير الحجز حتى يقرروا.</p>
        : <p>تأكيد: {absent} لم يحضر بعد انتظار موعد الحصة. {outcome} لا يمكن التراجع.</p>}
      <div className="actions">
        <button className="primary" disabled={busy} onClick={submit}>{escalates ? "أرسل البلاغ إلى الدعم" : "أؤكد عدم الحضور"}</button>
        <button disabled={busy} onClick={() => setConfirming(false)}>تراجع</button>
      </div>
    </div>
  );
}
