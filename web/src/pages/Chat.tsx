import { createContext, useContext, useEffect, useState, type ReactNode } from "react";
import { get, post } from "../api";
import { formatWhen } from "../labels";
import type { BookingMessage } from "../types";
import { Empty, ErrorNote, errorMessage, useLoad } from "../ui";
import { useFeedback } from "../feedback";

/** حالات الحجز التي تسمح بإرسال الرسائل (تطابق الخادم: بعد قبول الطلب وحتى بدء الحصة). */
const UnreadContext = createContext<(bookingId: string) => number>(() => 0);

/** عدد الرسائل غير المقروءة لكل حجز: طلب واحد للتطبيق كله، يتحدث فوريًا مع كل إشعار، ويغذي شارة زر المحادثة في كل بطاقة. */
export function UnreadMessagesProvider({ children }: { children: ReactNode }) {
  const r = useLoad(() => get<{ bookingId: string; count: number }[]>("/me/unread-messages"), [], { live: ["notification"] });
  const map = new Map((r.data ?? []).map(x => [x.bookingId, x.count]));
  return <UnreadContext.Provider value={id => map.get(id) ?? 0}>{children}</UnreadContext.Provider>;
}

export const canChat = (status: string) => ["PendingPayment", "Confirmed", "InProgress"].includes(status);

function Thread({ bookingId, canSend }: { bookingId: string; canSend: boolean }) {
  const list = useLoad(() => get<BookingMessage[]>(`/bookings/${bookingId}/messages?take=50`), [bookingId], { live: ["message"] });
  const [body, setBody] = useState("");
  const fb = useFeedback();
  const [busy, setBusy] = useState(false);
  const [reporting, setReporting] = useState<string | null>(null);
  const [reason, setReason] = useState("");
  const [note, setNote] = useState("");

  // عند عرض المحادثة (وكلما وصلت رسالة وهي مفتوحة) تُعلَّم رسائل الطرف الآخر مقروءة فيتصفّر عدّاد الحجز
  const theirs = list.data?.filter(m => !m.fromMe).length ?? 0;
  useEffect(() => {
    if (theirs > 0) void post(`/bookings/${bookingId}/messages/read`).catch(() => { /* الشارة تتصحح لاحقًا */ });
  }, [bookingId, theirs]);

  async function send() {
    setBusy(true);
    try { await post(`/bookings/${bookingId}/messages`, { body: body.trim() }); setBody(""); list.reload(); }
    catch (e) { fb.error(errorMessage(e)); } finally { setBusy(false); }
  }
  async function report(id: string) {
    try { await post(`/bookings/${bookingId}/messages/${id}/report`, { reason: reason.trim() }); setReporting(null); setReason(""); setNote("وصل بلاغك إلى فريق الدعم."); }
    catch (e) { fb.error(errorMessage(e)); }
  }

  return (
    <div className="notice">
      <ErrorNote error={list.error} />
      {list.data?.length === 0 && <Empty>لا رسائل بعد.</Empty>}
      <ul className="chat">
        {list.data?.map(m => (
          <li key={m.id} className={m.fromMe ? "me" : "them"}>
            <p>{m.body}</p>
            <span className="meta">{m.fromMe ? "أنا" : m.senderRole === "Teacher" ? "المدرس" : "الطالب"} • {formatWhen(m.createdAtUtc)}</span>
            {!m.fromMe && <button className="link" onClick={() => setReporting(reporting === m.id ? null : m.id)}>إبلاغ</button>}
            {reporting === m.id && (
              <div>
                <label>سبب البلاغ<input value={reason} maxLength={300} onChange={e => setReason(e.target.value)} /></label>
                <button disabled={reason.trim().length < 3} onClick={() => report(m.id)}>إرسال البلاغ</button>
              </div>
            )}
          </li>
        ))}
      </ul>
      {note && <p role="status" className="hint">{note}</p>}
      {canSend ? (
        <>
          <label>رسالتك<textarea rows={2} maxLength={1000} value={body} onChange={e => setBody(e.target.value)} /></label>
          <button className="primary" disabled={busy || !body.trim()} onClick={send}>إرسال</button>
          <button onClick={list.reload}>تحديث</button>
          <p className="hint">للتنسيق حول الحصة فقط. لا تشارك أرقامًا أو بيانات شخصية خارج المنصة.</p>
        </>
      ) : <p className="hint">المحادثة مغلقة لهذا الحجز؛ يمكنك قراءة الرسائل السابقة فقط.</p>}
    </div>
  );
}

export function ChatSection({ bookingId, status }: { bookingId: string; status: string }) {
  const [open, setOpen] = useState(false);
  const unread = useContext(UnreadContext)(bookingId);
  return (
    <div className={open ? undefined : "inline-action"}>
      <button onClick={() => setOpen(o => !o)}>
        {open ? "إخفاء المحادثة" : "المحادثة"}
        {!open && unread > 0 && <span className="unread-badge" aria-label={`${unread} رسالة غير مقروءة`}>{unread}</span>}
      </button>
      {open && <Thread bookingId={bookingId} canSend={canChat(status)} />}
    </div>
  );
}
