import { useState, type FormEvent } from "react";
import { get, post } from "../api";
import { formatWhen, ticketCategoryAr, ticketStatusAr } from "../labels";
import type { Paged, Ticket, TicketCategory, TicketDetail } from "../types";
import { Empty, ErrorNote, Page, StatusPill, ticketTone, useLoad, Busy } from "../ui";
import { useFeedback } from "../feedback";
import { Pager } from "../pager";

function TicketView({ id, onClose }: { id: string; onClose: () => void }) {
  const fb = useFeedback();
  const d = useLoad(() => get<TicketDetail>(`/support/tickets/${id}`), [id], { live: ["notification"] });
  const [body, setBody] = useState("");
  const [error, setError] = useState<unknown>(null);
  async function reply(e: FormEvent) {
    e.preventDefault(); setError(null);
    try { await post(`/support/tickets/${id}/messages`, { body }); setBody(""); fb.success("أُرسل ردّك إلى الدعم."); d.reload(); } catch (err) { setError(err); }
  }
  return (
    <div className="card">
      <button className="link" onClick={onClose}>رجوع للقائمة</button>
      <ErrorNote error={d.error} /><Busy load={d} />
      {d.data && (
        <>
          <h2>{d.data.ticket.subject} <span className="hint" dir="ltr">{d.data.ticket.reference}</span></h2>
          <p><StatusPill tone={ticketTone(d.data.ticket.status)}>{ticketStatusAr[d.data.ticket.status] ?? d.data.ticket.status}</StatusPill></p>
          <p>{d.data.ticket.description}</p>
          <ul className="thread">
            {d.data.messages.map(m => (
              <li key={m.id} className={m.isStaff ? "staff" : "mine"}>
                <p>{m.body}</p><span className="meta">{m.isStaff ? "فريق الدعم" : "أنت"} • {formatWhen(m.createdAtUtc)}</span>
              </li>
            ))}
          </ul>
          {d.data.ticket.status !== "Closed" && (
            <form onSubmit={reply} className="form">
              <label>ردّك<textarea value={body} onChange={e => setBody(e.target.value)} rows={3} required /></label>
              <ErrorNote error={error} />
              <button className="primary" disabled={!body.trim()}>إرسال الرد</button>
            </form>
          )}
        </>
      )}
    </div>
  );
}

const PAGE_SIZE = 10;

export function Support() {
  const fb = useFeedback();
  const [page, setPage] = useState(1);
  const list = useLoad(() => get<Paged<Ticket>>(`/support/tickets?pageSize=${PAGE_SIZE}&page=${page}`), [page], { live: ["notification"] });
  const [open, setOpen] = useState<string | null>(null);
  const [f, setF] = useState({ category: "Booking" as TicketCategory, subject: "", description: "" });
  const [error, setError] = useState<unknown>(null);
  const [created, setCreated] = useState<Ticket | null>(null);

  async function create(e: FormEvent) {
    e.preventDefault(); setError(null);
    try {
      const t = await post<Ticket>("/support/tickets", { ...f, bookingId: null, urgent: false });
      fb.success("فُتحت التذكرة وسيردّ عليك فريق الدعم."); setCreated(t); setF({ category: "Booking", subject: "", description: "" }); setPage(1); list.reload();
    } catch (err) { setError(err); }
  }

  if (open) return <Page title="الدعم" lead="تابع بلاغك وراسل فريق الدعم."><TicketView id={open} onClose={() => { setOpen(null); list.reload(); }} /></Page>;
  return (
    <Page title="الدعم" lead="أرسل بلاغًا لفريق الدعم وتابع الردود هنا.">
      <p className="notice" role="note">في حالة طارئة أثناء حصة اتصل بالطوارئ <strong dir="ltr">911</strong> أولًا.</p>
      <form onSubmit={create} className="form cols card">
        <h2 className="wide">بلاغ جديد</h2>
        <label>نوع المشكلة
          <select value={f.category} onChange={e => setF(s => ({ ...s, category: e.target.value as TicketCategory }))}>
            {Object.entries(ticketCategoryAr).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
          </select>
        </label>
        <label>العنوان<input value={f.subject} onChange={e => setF(s => ({ ...s, subject: e.target.value }))} minLength={3} maxLength={120} required /></label>
        <label className="wide">التفاصيل<textarea rows={4} value={f.description} onChange={e => setF(s => ({ ...s, description: e.target.value }))} required /></label>
        <ErrorNote error={error} />
        <button className="primary">إرسال البلاغ</button>
        {created && <p role="status" className="hint">وصلنا بلاغك برقم <strong dir="ltr">{created.reference}</strong>.</p>}
      </form>

      <h2>بلاغاتي</h2>
      <ErrorNote error={list.error} /><Busy load={list} />
      {list.data?.items.length === 0 && <Empty>ليس لديك بلاغات.</Empty>}
      <ul className="cards">
        {list.data?.items.map(t => (
          <li key={t.id} className="card">
            <h2><button className="link" onClick={() => setOpen(t.id)}>{t.subject}</button></h2>
            <p className="meta"><span dir="ltr">{t.reference}</span> • <StatusPill tone={ticketTone(t.status)}>{ticketStatusAr[t.status] ?? t.status}</StatusPill></p>
          </li>
        ))}
      </ul>
      <Pager data={list.data} page={page} pageSize={PAGE_SIZE} onPage={setPage} />
    </Page>
  );
}
