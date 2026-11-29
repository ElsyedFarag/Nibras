import { useState } from "react";
import { get, post } from "../api";
import { can, useAuth } from "../auth";
import { dataStatusAr } from "./Account";
import { disputeDecisionAr, disputeReasonAr, formatMoney, formatWhen, priorityAr, reasonAr, ticketCategoryAr, ticketStatusAr, bookingStatusAr, paymentStatusAr, roleAr } from "../labels";
import type { MessageReportItem, ReportedConversation, ReviewReportItem, AdminDispute, AdminDisputeListItem, AdminTicket, AdminTicketListItem, AdminDataRequest, NoShowEvidence, Paged } from "../types";
import { Empty, ErrorNote, Page, StatusPill, ticketTone, useLoad, Busy } from "../ui";
import { useFeedback } from "../feedback";
import { Pager, useListQuery } from "../pager";

const PAGE_SIZE = 15;

/** مراجعة استئناف القرار (FR-LSN-07): للمدير فقط، ومن غير من أصدر القرار الأول. */
function AppealReview({ dispute, payment, onDone }: { dispute: AdminDispute["dispute"]; payment: AdminDispute["payment"]; onDone: () => void }) {
  const fb = useFeedback();
  const { user } = useAuth();
  const [note, setNote] = useState("");
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);
  const [refundKind, setRefundKind] = useState<"PartialRefund" | "FullRefund" | "None">(payment ? "PartialRefund" : "None");
  const [amount, setAmount] = useState("");
  if (!dispute.appealStatus) return null;
  const remaining = payment ? Math.max(0, payment.amount - payment.refundedAmount - payment.refundReserved) : 0;
  const amountOk = refundKind !== "PartialRefund" || (Number(amount) > 0 && Number(amount) < remaining);

  async function review(outcome: "Upheld" | "Overturned") {
    setBusy(true); setError(null);
    try {
      const body: Record<string, unknown> = { outcome, note: note.trim() };
      if (outcome === "Overturned" && refundKind !== "None") {
        body.decision = refundKind;
        if (refundKind === "PartialRefund") body.amount = Number(amount);
      }
      if (outcome === "Overturned" && !(await fb.confirm({
        title: "قبول الاستئناف؟",
        message: refundKind === "None" ? "ستُوسم الدفعة للمراجعة اليدوية دون إنشاء استرداد." : "سيُنشأ طلب استرداد جديد بانتظار اعتماد المالية.",
        confirmText: "قبول الاستئناف", tone: "warning" }))) { setBusy(false); return; }
      await post(`/admin/disputes/${dispute.id}/appeal/review`, body);
      fb.success(outcome === "Upheld" ? "أُيّد القرار الأول وأُبلغ الطرفان." : refundKind === "None" ? "قُبل الاستئناف. تُوسم الدفعة للمراجعة اليدوية." : "قُبل الاستئناف وأُرسل طلب الاسترداد إلى المالية.");
      onDone();
    }
    catch (e) { setError(e); } finally { setBusy(false); }
  }
  const status = { Pending: "قيد المراجعة", Upheld: "أُيّد القرار", Overturned: "قُبل الاستئناف" }[dispute.appealStatus];
  return (
    <div className="notice">
      <p><strong>استئناف على القرار: {status}</strong></p>
      {dispute.appealReason && <p>{dispute.appealReason}</p>}
      {dispute.appealNote && <p className="hint">تعليل المراجعة: {dispute.appealNote}</p>}
      {dispute.appealStatus === "Pending" && (user?.roles.includes("Admin")
        ? (
          <>
            <label>تعليل قرار الاستئناف (مطلوب)<textarea value={note} maxLength={500} onChange={e => setNote(e.target.value)} /></label>
            <label>الأثر المالي عند قبول الاستئناف
              <select value={refundKind} onChange={e => setRefundKind(e.target.value as typeof refundKind)}>
                <option value="PartialRefund" disabled={!payment}>استرداد جزئي للطالب</option>
                <option value="FullRefund" disabled={!payment}>استرداد كامل للطالب (يُلغى الحجز)</option>
                <option value="None">دون استرداد الآن (تُوسم الدفعة للمراجعة اليدوية)</option>
              </select>
            </label>
            {refundKind === "PartialRefund" && (
              <label>مبلغ الاسترداد (أقل من {formatMoney(remaining, payment?.currency)})
                <input type="number" min="0" step="0.01" value={amount} onChange={e => setAmount(e.target.value)} />
              </label>
            )}
            <ErrorNote error={error} />
            <div className="actions">
              <button disabled={busy || note.trim().length < 3} onClick={() => review("Upheld")}>تأييد القرار</button>
              <button className="danger" disabled={busy || note.trim().length < 3 || !amountOk} onClick={() => review("Overturned")}>قبول الاستئناف</button>
            </div>
            <p className="hint">عند اختيار استرداد يُنشأ طلب استرداد بحالة «بانتظار الاعتماد» يعتمده موظف المالية من شاشة الاستردادات؛ لا يتحرك مال قبل ذلك.</p>
          </>
        )
        : <p className="hint">يراجع الاستئناف مدير النظام.</p>)}
    </div>
  );
}

function DisputeDetail({ id, onDone }: { id: string; onDone: () => void }) {
  const fb = useFeedback();
  const d = useLoad(() => get<AdminDispute>(`/admin/disputes/${id}`), [id]);
  const [decision, setDecision] = useState<"Rejected" | "FullRefund" | "PartialRefund">("Rejected");
  const [note, setNote] = useState("");
  const [amount, setAmount] = useState("");
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);

  async function submit() {
    if (decision !== "Rejected" && !(await fb.confirm({ title: decision === "FullRefund" ? "استرداد كامل للطالب؟" : "استرداد جزئي للطالب؟", message: "يُنشأ طلب استرداد بانتظار اعتماد المالية، ولا يتحرك مال قبل ذلك.", confirmText: "تسجيل القرار", tone: "warning" }))) return;
    setBusy(true); setError(null);
    try {
      await post(`/admin/disputes/${id}/decision`, {
        decision, note: note.trim(), amount: decision === "PartialRefund" ? Number(amount) : null
      });
      fb.success(decision === "Rejected" ? "رُفض النزاع وأُبلغ الطرفان." : "سُجّل القرار وأُرسل طلب الاسترداد إلى المالية.");
      onDone();
    } catch (e) { setError(e); } finally { setBusy(false); }
  }

  const x = d.data;
  return (
    <div className="card">
      <button className="link" onClick={onDone}>رجوع للقائمة</button>
      <ErrorNote error={d.error} /><Busy load={d} />
      {x && (
        <>
          <h2>نزاع: {disputeReasonAr[x.dispute.reason] ?? x.dispute.reason}</h2>
          <p className="meta">فتحه: {roleAr[x.dispute.openedByRole] ?? x.dispute.openedByRole} • {formatWhen(x.dispute.createdAtUtc)} • حالة الحجز: {bookingStatusAr[x.bookingStatus]}</p>
          <p>{x.dispute.details}</p>
          <p className="meta">سعر الحصة {formatMoney(x.lessonPrice)} + السفر {formatMoney(x.travelFee)}</p>
          {!x.payment && <p className="hint" role="note">لا توجد دفعة مؤكدة لهذا الحجز، لذلك لا يمكن اختيار الاسترداد؛ يمكنك رفض النزاع فقط.</p>}
          {x.payment && (
            <p className="meta">الدفع: {paymentStatusAr[x.payment.status] ?? x.payment.status} — {formatMoney(x.payment.amount, x.payment.currency)} • مسترد {formatMoney(x.payment.refundedAmount, x.payment.currency)} • محجوز للاسترداد {formatMoney(x.payment.refundReserved, x.payment.currency)}</p>
          )}
          <h3>سجل الحجز</h3>
          <ul>{x.history.map((h, i) => <li key={i}>{h.from ? bookingStatusAr[h.from] + " ← " : ""}{bookingStatusAr[h.to]} — {formatWhen(h.atUtc)}{reasonAr(h.reason) ? ` (${reasonAr(h.reason)})` : ""}</li>)}</ul>
          {x.dispute.status === "Resolved" ? (
            <>
              <p><strong>القرار:</strong> {x.dispute.decision ? disputeDecisionAr[x.dispute.decision] : ""} — {x.dispute.decisionNote}</p>
              <AppealReview dispute={x.dispute} payment={x.payment} onDone={d.reload} />
            </>
          ) : (
            <>
              <label>القرار
                <select value={decision} onChange={e => setDecision(e.target.value as typeof decision)}>
                  <option value="Rejected">{disputeDecisionAr.Rejected}</option>
                  <option value="FullRefund" disabled={!x.payment}>{disputeDecisionAr.FullRefund}</option>
                  <option value="PartialRefund" disabled={!x.payment}>{disputeDecisionAr.PartialRefund}</option>
                </select>
              </label>
              {decision === "PartialRefund" && (
                <label>مبلغ الاسترداد
                  <input type="number" min="0" step="0.01" value={amount} onChange={e => setAmount(e.target.value)} />
                </label>
              )}
              <label>تعليل القرار (مطلوب)
                <textarea rows={3} value={note} onChange={e => setNote(e.target.value)} />
              </label>
              <ErrorNote error={error} />
              <div className="actions">
                <button className="primary" disabled={busy || note.trim().length < 3 || (decision === "PartialRefund" && !(Number(amount) > 0))} onClick={submit}>تسجيل القرار</button>
              </div>
              <p className="hint">الأثر المالي يمر بموافقة المالية؛ القرار يُسجَّل في سجل التدقيق.</p>
            </>
          )}
        </>
      )}
    </div>
  );
}

function Disputes({ initialStatus = "Open" }: { initialStatus?: "Open" | "Resolved" | "Appeal" }) {
  const [open, setOpen] = useState<string | null>(null);
  const [status, setStatus] = useState<"Open" | "Resolved" | "Appeal">(initialStatus);
  const [tick, setTick] = useState(0);
  const [page, setPage] = useState(1);
  const list = useLoad(() => get<Paged<AdminDisputeListItem>>(status === "Appeal"
    ? `/admin/disputes?appealPending=true&pageSize=${PAGE_SIZE}&page=${page}` : `/admin/disputes?status=${status}&pageSize=${PAGE_SIZE}&page=${page}`), [status, tick, page], { live: ["admin"] });
  if (open) return <DisputeDetail id={open} onDone={() => { setOpen(null); setTick(t => t + 1); }} />;
  return (
    <div>
      <label>الحالة
        <select value={status} onChange={e => { setStatus(e.target.value as "Open" | "Resolved" | "Appeal"); setPage(1); }}>
          <option value="Open">مفتوحة</option><option value="Resolved">محسومة</option><option value="Appeal">استئناف بانتظار المراجعة</option>
        </select>
      </label>
      <ErrorNote error={list.error} /><Busy load={list} />
      {list.data && list.data.items.length === 0 && <Empty>{status === "Appeal" ? "لا استئنافات بانتظار المراجعة." : "لا نزاعات."}</Empty>}
      {list.data?.items.map(x => (
        <div className="card" key={x.id}>
          <strong>{disputeReasonAr[x.reason] ?? x.reason}</strong>
          <span className="meta"> • {roleAr[x.openedByRole] ?? x.openedByRole} • {formatWhen(x.createdAtUtc)}</span>
          {x.appealStatus === "Pending" && <span className="badge appeal-badge">استئناف بانتظار المراجعة{x.appealedAtUtc ? ` • ${formatWhen(x.appealedAtUtc)}` : ""}</span>}
          <div className="actions"><button onClick={() => setOpen(x.id)}>فتح</button></div>
        </div>
      ))}
      <Pager data={list.data} page={page} pageSize={PAGE_SIZE} onPage={setPage} />
    </div>
  );
}

const NO_SHOW_SUBJECT = "بلاغ عدم حضور بلا إثبات دخول";
type NoShowChoice = "TeacherAbsent" | "StudentAbsent" | "Dismiss";

/** قرار الدعم على بلاغ عدم حضور تعذر إثباته آليًا: يعرض أدلة الدخول ثم يطبّق القرار (إلغاء/استرداد أو رفض) ويُغلق التذكرة. */
export function NoShowDecisionPanel({ ticketId, onDone }: { ticketId: string; onDone: () => void }) {
  const fb = useFeedback();
  const ev = useLoad(() => get<NoShowEvidence>(`/admin/support/tickets/${ticketId}/no-show`), [ticketId]);
  const [choice, setChoice] = useState<NoShowChoice | "">("");
  const [note, setNote] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const e = ev.data;
  if (!e || !e.canDecide) return <ErrorNote error={ev.error} />;

  const reporterAr = e.reporter === "Teacher" ? "المدرس" : "الطالب";
  const joined = (name: string, at: string | null) => at ? `${name}: دخل ${formatWhen(at)}` : `${name}: لم يدخل`;
  const effect: Record<NoShowChoice, string> = {
    TeacherAbsent: "يُلغى الحجز ويُسترد المبلغ كاملًا للطالب، وتُسجَّل ملاحظة على المدرس.",
    StudentAbsent: "يُلغى الحجز بلا استرداد ويُعترف بالمبلغ للمدرس.",
    Dismiss: "يبقى الحجز كما هو، ويُبلَّغ صاحب البلاغ بالرفض."
  };
  const canSubmit = choice !== "" && note.trim().length >= 5;

  async function submit() {
    if (!choice) return;
    setBusy(true); setError(null);
    try {
      await post(`/admin/support/tickets/${ticketId}/no-show-decision`, { decision: choice, note: note.trim() });
      fb.success("طُبّق القرار وأُغلق البلاغ.");
      onDone();
    } catch (x) { setError(x); } finally { setBusy(false); }
  }

  return (
    <div className="notice noshow-decision" role="group" aria-label="قرار على بلاغ عدم الحضور">
      <h3>القرار على بلاغ عدم الحضور</h3>
      <p>أبلغ <strong>{reporterAr}</strong> أن الطرف الآخر لم يحضر، ولم يدخل الغرفة قبل إغلاق الرابط.</p>
      <ul className="evidence">
        <li>{e.mode === "Online" ? "حصة أونلاين" : "حصة حضورية"} • {formatWhen(e.startUtc)} • {formatMoney(e.total)}</li>
        <li>{joined(`المدرس ${e.teacherName}`, e.teacherJoinedAtUtc)}</li>
        <li>{joined(`الطالب ${e.studentName}`, e.studentJoinedAtUtc)}</li>
        <li>حالة الحجز: {bookingStatusAr[e.bookingStatus] ?? e.bookingStatus}</li>
      </ul>
      {e.bookingStatus !== "Confirmed" && <p className="hint">الحجز لم يعد «مؤكد»، فلا يمكن إلا رفض البلاغ.</p>}
      <fieldset className="choices" disabled={busy}>
        <legend>القرار</legend>
        {(["TeacherAbsent", "StudentAbsent", "Dismiss"] as const)
          .filter(c => c === "Dismiss" || e.bookingStatus === "Confirmed")
          .map(c => (
            <label key={c} className="choice-row">
              <input type="radio" name="noshow" checked={choice === c} onChange={() => setChoice(c)} />
              <span><strong>{c === "TeacherAbsent" ? "المدرس لم يحضر" : c === "StudentAbsent" ? "الطالب لم يحضر" : "رفض البلاغ"}</strong><small>{effect[c]}</small></span>
            </label>
          ))}
      </fieldset>
      <label>مبرر القرار (يصل للأطراف ويُسجَّل)
        <textarea rows={2} maxLength={500} value={note} onChange={x => setNote(x.target.value)} />
      </label>
      <ErrorNote error={error} />
      <div className="actions">
        <button className="primary" disabled={busy || !canSubmit} onClick={submit}>{busy ? "جارٍ التنفيذ…" : "تطبيق القرار"}</button>
      </div>
    </div>
  );
}

function TicketDetail({ id, onDone }: { id: string; onDone: () => void }) {
  const fb = useFeedback();
  const [tick, setTick] = useState(0);
  const d = useLoad(() => get<AdminTicket>(`/admin/support/tickets/${id}`), [id, tick]);
  const [body, setBody] = useState("");
  const [internal, setInternal] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);

  async function act(fn: () => Promise<unknown>) {
    setBusy(true); setError(null);
    try { await fn(); setTick(t => t + 1); } catch (e) { setError(e); } finally { setBusy(false); }
  }
  const t = d.data;
  return (
    <div className="card">
      <button className="link" onClick={onDone}>رجوع للقائمة</button>
      <ErrorNote error={d.error} /><Busy load={d} />
      {t && (
        <>
          <h2>{t.ticket.reference} — {t.ticket.subject}</h2>
          <p className="meta">{ticketCategoryAr[t.ticket.category]} • {priorityAr[t.ticket.priority] ?? t.ticket.priority} • <StatusPill tone={ticketTone(t.ticket.status)}>{ticketStatusAr[t.ticket.status] ?? t.ticket.status}</StatusPill></p>
          <p>{t.ticket.description}</p>
          {t.booking && (
            <p className="meta">الحجز: {bookingStatusAr[t.booking.status]} • {formatWhen(t.booking.startUtc)} • {formatMoney(t.booking.lessonPrice + t.booking.travelFee)}{t.booking.payment ? ` • دفع: ${paymentStatusAr[t.booking.payment.status] ?? t.booking.payment.status}` : ""}</p>
          )}
          {t.ticket.subject === NO_SHOW_SUBJECT && t.ticket.bookingId && !["Resolved", "Closed"].includes(t.ticket.status) &&
            <NoShowDecisionPanel ticketId={id} onDone={() => setTick(x => x + 1)} />}
          <h3>المراسلات</h3>
          {t.messages.map(m => (
            <p key={m.id} className={m.isStaff ? "staff" : ""}>
              <strong>{m.isStaff ? (m.isInternal ? "ملاحظة داخلية" : "الدعم") : "المستخدم"}:</strong> {m.body}
              <span className="meta"> {formatWhen(m.createdAtUtc)}</span>
            </p>
          ))}
          <label>رد
            <textarea rows={3} value={body} onChange={e => setBody(e.target.value)} />
          </label>
          <label><input type="checkbox" checked={internal} onChange={e => setInternal(e.target.checked)} /> ملاحظة داخلية (لا تظهر للمستخدم)</label>
          <ErrorNote error={error} />
          <div className="actions">
            <button disabled={busy} onClick={() => act(() => post(`/admin/support/tickets/${id}/claim`, {}))}>استلام</button>
            <button className="primary" disabled={busy || !body.trim()} onClick={() => act(async () => { await post(`/admin/support/tickets/${id}/reply`, { body: body.trim(), internal }); setBody(""); fb.success(internal ? "حُفظت الملاحظة الداخلية." : "أُرسل الرد للمستخدم."); })}>إرسال</button>
            <button disabled={busy} onClick={() => act(() => post(`/admin/support/tickets/${id}/status`, { status: "Resolved" }))}>تم الحل</button>
            <button disabled={busy} onClick={() => act(() => post(`/admin/support/tickets/${id}/status`, { status: "Closed" }))}>إغلاق</button>
          </div>
        </>
      )}
    </div>
  );
}

function Tickets() {
  const [open, setOpen] = useState<string | null>(null);
  const [mine, setMine] = useState(false);
  const [tStatus, setTStatus] = useState("");
  const [page, setPage] = useState(1);
  const list = useLoad(() => get<Paged<AdminTicketListItem>>(`/admin/support/tickets?pageSize=${PAGE_SIZE}&page=${page}${mine ? "&mine=true" : ""}${tStatus ? `&status=${tStatus}` : ""}`), [mine, open, page, tStatus], { live: ["admin"] });
  if (open) return <TicketDetail id={open} onDone={() => setOpen(null)} />;
  return (
    <div>
      <label><input type="checkbox" checked={mine} onChange={e => { setMine(e.target.checked); setPage(1); }} /> تذاكري فقط</label>
      <label>الحالة
        <select value={tStatus} onChange={e => { setTStatus(e.target.value); setPage(1); }}>
          <option value="">الكل</option>
          {Object.entries(ticketStatusAr).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
        </select>
      </label>
      <ErrorNote error={list.error} /><Busy load={list} />
      {list.data && list.data.items.length === 0 && <Empty>لا تذاكر.</Empty>}
      {list.data?.items.map(x => (
        <div className="card" key={x.id}>
          <strong>{x.reference}</strong> — {x.subject}
          <span className="meta"> • {ticketCategoryAr[x.category]} • {priorityAr[x.priority] ?? x.priority} • <StatusPill tone={ticketTone(x.status)}>{ticketStatusAr[x.status] ?? x.status}</StatusPill></span>
          <div className="actions"><button onClick={() => setOpen(x.id)}>فتح</button></div>
        </div>
      ))}
      <Pager data={list.data} page={page} pageSize={PAGE_SIZE} onPage={setPage} />
    </div>
  );
}

function ReviewReports() {
  const fb = useFeedback();
  const [tick, setTick] = useState(0);
  const list = useLoad(() => get<Paged<ReviewReportItem>>("/admin/review-reports?status=Open&pageSize=50"), [tick], { live: ["admin"] });
  const [notes, setNotes] = useState<Record<string, string>>({});
  const [error, setError] = useState<unknown>(null);
  async function resolve(id: string, decision: "Upheld" | "Dismissed") {
    setError(null);
    try { await post(`/admin/review-reports/${id}/resolve`, { decision, note: (notes[id] ?? "").trim() }); fb.success(decision === "Upheld" ? "أُخفي التقييم." : "رُفض البلاغ وبقي التقييم ظاهرًا."); setTick(t => t + 1); }
    catch (e) { setError(e); }
  }
  return (
    <div>
      <ErrorNote error={list.error ?? error} />
      {list.data && list.data.items.length === 0 && <Empty>لا بلاغات مفتوحة.</Empty>}
      {list.data?.items.map(x => (
        <div className="card" key={x.id}>
          <p><strong>{x.rating} من 5</strong> — {x.comment ?? "بلا تعليق"}</p>
          <p className="meta">سبب البلاغ: {x.reason} • {formatWhen(x.createdAtUtc)}</p>
          <label>تعليل القرار (مطلوب)
            <input value={notes[x.id] ?? ""} onChange={e => setNotes(n => ({ ...n, [x.id]: e.target.value }))} />
          </label>
          <div className="actions">
            <button className="danger" disabled={(notes[x.id] ?? "").trim().length < 3} onClick={() => resolve(x.id, "Upheld")}>إخفاء التقييم</button>
            <button disabled={(notes[x.id] ?? "").trim().length < 3} onClick={() => resolve(x.id, "Dismissed")}>رفض البلاغ</button>
          </div>
        </div>
      ))}
    </div>
  );
}

function MessageReports() {
  const fb = useFeedback();
  const [tick, setTick] = useState(0);
  const [openId, setOpenId] = useState<string | null>(null);
  const list = useLoad(() => get<Paged<MessageReportItem>>("/admin/message-reports?status=Open&pageSize=50"), [tick], { live: ["admin"] });
  const convo = useLoad(() => (openId ? get<ReportedConversation>(`/admin/message-reports/${openId}`) : Promise.resolve(null)), [openId]);
  const [note, setNote] = useState("");
  const [error, setError] = useState<unknown>(null);
  async function resolve(decision: "Reviewed" | "Dismissed") {
    setError(null);
    try { await post(`/admin/message-reports/${openId}/resolve`, { decision, note: note.trim() || null }); setOpenId(null); setNote(""); fb.success("سُجّلت معالجة البلاغ."); setTick(t => t + 1); }
    catch (e) { setError(e); }
  }
  if (openId) {
    const c = convo.data;
    return (
      <div className="card">
        <button className="link" onClick={() => setOpenId(null)}>رجوع للقائمة</button>
        <ErrorNote error={convo.error ?? error} />
        {c && (
          <>
            <p className="meta">سبب البلاغ: {c.reason}</p>
            <ul className="chat">
              {c.messages.map(m => (
                <li key={m.id} className={m.isReported ? "them" : "me"}>
                  <p>{m.body}</p>
                  <span className="meta">{m.senderRole === "Teacher" ? "المدرس" : "الطالب"} • {formatWhen(m.createdAtUtc)}{m.isReported ? " • المبلَّغ عنها" : ""}</span>
                </li>
              ))}
            </ul>
            <label>ملاحظة (اختيارية)<input value={note} onChange={e => setNote(e.target.value)} maxLength={500} /></label>
            <div className="actions">
              <button className="primary" onClick={() => resolve("Reviewed")}>تمت المراجعة</button>
              <button onClick={() => resolve("Dismissed")}>رفض البلاغ</button>
            </div>
            <p className="hint">اطلاعك على هذه المحادثة مسجَّل في سجل التدقيق.</p>
          </>
        )}
      </div>
    );
  }
  return (
    <div>
      <ErrorNote error={list.error} /><Busy load={list} />
      {list.data && list.data.items.length === 0 && <Empty>لا بلاغات مفتوحة.</Empty>}
      {list.data?.items.map(x => (
        <div className="card" key={x.id}>
          <strong>{x.reason}</strong><span className="meta"> • {formatWhen(x.createdAtUtc)}</span>
          <div className="actions"><button onClick={() => setOpenId(x.id)}>فتح المحادثة</button></div>
        </div>
      ))}
    </div>
  );
}

const dataTypeLabel: Record<string, string> = { Access: "اطلاع", Correction: "تصحيح", Deletion: "حذف", Objection: "اعتراض" };

/** طلبات أصحاب البيانات: معالجة بمهلة؛ إخفاء الحساب لمدير النظام فقط. */
function DataRequests() {
  const fb = useFeedback();
  const { user } = useAuth();
  const list = useLoad(() => get<Paged<AdminDataRequest>>("/admin/data-requests?pageSize=50"), []);
  const [error, setError] = useState<unknown>(null);
  const [notes, setNotes] = useState<Record<string, string>>({});

  async function act(id: string, path: string, body?: object) {
    setError(null);
    try { await post(`/admin/data-requests/${id}/${path}`, body); fb.success("تم تحديث الطلب."); list.reload(); } catch (err) { setError(err); }
  }
  const isAdmin = !!user?.roles.includes("Admin");
  return (
    <section>
      <ErrorNote error={list.error ?? error} />
      {list.data && list.data.items.length === 0 && <Empty>لا توجد طلبات.</Empty>}
      {list.data?.items.map(r => {
        const open = r.status === "Open" || r.status === "InProgress";
        return (
          <article key={r.id} className="card">
            <h3>{dataTypeLabel[r.type]} — {dataStatusAr[r.status]}{r.isOverdue ? " (متأخر)" : ""}</h3>
            <p>{r.details}</p>
            <p className="meta">المهلة: {formatWhen(r.dueAtUtc)}</p>
            {open && (
              <div className="row">
                <label>ملاحظة<input value={notes[r.id] ?? ""} onChange={e => setNotes({ ...notes, [r.id]: e.target.value })} /></label>
                {r.status === "Open" && <button onClick={() => act(r.id, "resolve", { status: "InProgress", note: notes[r.id] || null })}>بدء المعالجة</button>}
                {r.type !== "Deletion" && <button onClick={() => act(r.id, "resolve", { status: "Completed", note: notes[r.id] || null })}>إتمام</button>}
                <button onClick={() => act(r.id, "resolve", { status: "Rejected", note: notes[r.id] || null })}>رفض</button>
                {r.type === "Deletion" && r.status === "InProgress" && isAdmin &&
                  <button className="danger" onClick={() => act(r.id, "anonymize")}>تنفيذ الإخفاء</button>}
              </div>
            )}
          </article>
        );
      })}
    </section>
  );
}

export function AdminSupport() {
  const { user } = useAuth();
  const q = useListQuery({ tab: "disputes" }, { tab: ["disputes", "tickets", "reports", "messages", "data"] });
  const tab = q.values.tab as "disputes" | "tickets" | "reports" | "messages" | "data";
  const setTab = (t: typeof tab) => q.update({ tab: t });
  // المدير دون دور الدعم يرى النزاعات والاستئنافات فقط (بقية التبويبات لموظفي الدعم)
  if (!can(user, "support.manage", "Support", "Admin")) return <p className="empty pad">هذه الصفحة لموظفي الدعم والإدارة.</p>;
  if (!can(user, "support.manage", "Support")) {
    return (
      <Page title="النزاعات والاستئنافات" lead="راجع الاستئنافات المقدّمة على قرارات النزاعات.">
        <Disputes initialStatus="Appeal" />
      </Page>
    );
  }
  return (
    <Page title="الدعم الداخلي" lead="التذاكر والنزاعات والبلاغات وطلبات البيانات.">
      <div className="tabs" role="tablist">
        <button role="tab" aria-selected={tab === "disputes"} onClick={() => setTab("disputes")}>النزاعات</button>
        <button role="tab" aria-selected={tab === "tickets"} onClick={() => setTab("tickets")}>التذاكر</button>
        <button role="tab" aria-selected={tab === "reports"} onClick={() => setTab("reports")}>بلاغات التقييمات</button>
        <button role="tab" aria-selected={tab === "messages"} onClick={() => setTab("messages")}>بلاغات الرسائل</button>
        <button role="tab" aria-selected={tab === "data"} onClick={() => setTab("data")}>طلبات البيانات</button>
      </div>
      {tab === "disputes" ? <Disputes /> : tab === "tickets" ? <Tickets /> : tab === "reports" ? <ReviewReports /> : tab === "data" ? <DataRequests /> : <MessageReports />}
    </Page>
  );
}
