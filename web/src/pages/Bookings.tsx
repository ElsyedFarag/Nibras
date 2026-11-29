import { useEffect, useState, type FormEvent, type ReactNode } from "react";
import { Link, useLocation, useSearchParams } from "react-router-dom";
import { get, post } from "../api";
import { CalendarButton } from "./CalendarButton";
import { LessonNoteSection } from "./LessonNote";
import { bookingStatusAr, disputeReasonAr, formatMoney, formatWhen, modeAr, newKey, reasonAr } from "../labels";
import type { Booking, CancellationPreview, Paged, Payment } from "../types";
import { RescheduleSection } from "./Reschedule";
import { MeetingButton, canJoinMeeting } from "./Meeting";
import { NoShowButton, canReportNoShow } from "./NoShow";
import { ChatSection, canChat } from "./Chat";
import { DisputeView } from "./DisputeNotice";
import { FilterChips, Pager, useListQuery } from "../pager";
import { Empty, ErrorNote, Page, useLoad, Loading, errorMessage } from "../ui";
import { useFeedback } from "../feedback";

function ReviewForm({ bookingId, onDone }: { bookingId: string; onDone: () => void }) {
  const fb = useFeedback();
  const [rating, setRating] = useState(5);
  const [comment, setComment] = useState("");
  const [error, setError] = useState<unknown>(null);
  const [sent, setSent] = useState(false);
  async function submit(e: FormEvent) {
    e.preventDefault(); setError(null);
    try { await post(`/bookings/${bookingId}/reviews`, { rating, comment: comment.trim() || null }); setSent(true); fb.success("شكرًا لتقييمك، وصل رأيك للمدرس."); onDone(); }
    catch (err) { setError(err); fb.error(errorMessage(err)); }
  }
  if (sent) return <p role="status" className="hint">شكرًا لتقييمك.</p>;
  return (
    <form onSubmit={submit} className="form notice">
      <label>تقييمك للمدرس
        <select value={rating} onChange={e => setRating(Number(e.target.value))}>
          {[5, 4, 3, 2, 1].map(n => <option key={n} value={n}>{n} من 5</option>)}
        </select>
      </label>
      <label>تعليق (اختياري)<textarea rows={2} value={comment} maxLength={1000} onChange={e => setComment(e.target.value)} /></label>
      <ErrorNote error={error} />
      <button className="primary">إرسال التقييم</button>
    </form>
  );
}

function DisputeForm({ bookingId, onDone }: { bookingId: string; onDone: () => void }) {
  const fb = useFeedback();
  const [reason, setReason] = useState("LessonNotHeld");
  const [details, setDetails] = useState("");
  const [error, setError] = useState<unknown>(null);
  async function submit(e: FormEvent) {
    e.preventDefault(); setError(null);
    try { await post(`/bookings/${bookingId}/disputes`, { reason, details: details.trim() }); fb.warning("فُتح النزاع وجُمّد المبلغ حتى يراجع الدعم الحالة.", { title: "تم فتح النزاع" }); onDone(); }
    catch (err) { setError(err); fb.error(errorMessage(err)); }
  }
  return (
    <form onSubmit={submit} className="form notice">
      <p className="hint">يمكنك فتح نزاع خلال مهلة محدودة بعد انتهاء الحصة. يُجمَّد المبلغ حتى يراجع الدعم الحالة.</p>
      <label>سبب النزاع
        <select value={reason} onChange={e => setReason(e.target.value)}>
          {Object.entries(disputeReasonAr).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
        </select>
      </label>
      <label>التفاصيل<textarea rows={3} value={details} onChange={e => setDetails(e.target.value)} required minLength={10} /></label>
      <ErrorNote error={error} />
      <button className="danger" disabled={details.trim().length < 10}>فتح النزاع</button>
    </form>
  );
}

function BookingRow({ b, highlight, onChange }: { b: Booking; highlight: boolean; onChange: () => void }) {
  const [error, setError] = useState<unknown>(null);
  const fb = useFeedback();
  const [payKey] = useState(newKey);
  const [busy, setBusy] = useState(false);

  const run = async (fn: () => Promise<unknown>, ok?: string) => {
    setBusy(true); setError(null);
    try { await fn(); if (ok) fb.success(ok); onChange(); } catch (e) { setError(e); fb.error(errorMessage(e)); } finally { setBusy(false); }
  };
  const [panel, setPanel] = useState<"review" | "dispute" | null>(null);
  const [fakePaymentId, setFakePaymentId] = useState<string | null>(null);
  const pay = () => run(async () => {
    const p = await post<Payment>(`/bookings/${b.id}/payments`, {}, { idempotencyKey: payKey });
    // بوابة الدفع التجريبية (تطوير): الرابط وهمي ولا يُفتح، فنعرض زر المحاكاة بدل التوجيه
    if (p.checkoutUrl?.includes("fake-pay.invalid")) { setFakePaymentId(p.id); return; }
    if (p.checkoutUrl) window.location.assign(p.checkoutUrl);
  });
  const simulatePaid = () => run(async () => { await post(`/dev/payments/${fakePaymentId}/simulate-paid`); setFakePaymentId(null); }, "تم الدفع (محاكاة تطوير).");
  // نافذة تأكيد بتفاصيل الاسترداد من الخادم، ثم الإلغاء
  const askCancel = () => run(async () => {
    const pv = await get<CancellationPreview>(`/bookings/${b.id}/cancellation-preview`);
    if (!pv.canCancel) {
      await fb.confirm({ title: "لا يمكن إلغاء هذا الحجز الآن", message: "انتهت مهلة الإلغاء أو تغيّرت حالة الحجز.", tone: "warning", alertOnly: true });
      return;
    }
    const yes = await fb.confirm({
      title: "إلغاء الحجز؟", tone: "danger", confirmText: "نعم، ألغِ الحجز", cancelText: "تراجع",
      message: <p>عند الإلغاء ستسترد <strong>{formatMoney(pv.totalRefund, pv.currency)}</strong> ({pv.lessonRefundPercent}% من سعر الحصة).</p>
    });
    if (!yes) return;
    await post(`/bookings/${b.id}/cancel`, { reason: null });
    fb.success(pv.totalRefund > 0 ? `أُلغي الحجز وسيُردّ ${formatMoney(pv.totalRefund, pv.currency)}.` : "أُلغي الحجز.");
  });
  const confirmDone = () => run(() => post(`/bookings/${b.id}/confirm-completion`), "تم تأكيد اكتمال الحصة. شكرًا لك.");

  const cancellable = ["PendingTeacherApproval", "PendingPayment", "Confirmed"].includes(b.status);
  return (
    <li className={`card ${highlight ? "highlight" : ""}`}>
      <div className="booking-head">
        <h2>{b.subjectNameAr} — {b.stageNameAr}</h2>
        <span className={`status s-${b.status}`}>{bookingStatusAr[b.status]}</span>
      </div>
      <p className="meta">مع {b.teacherDisplayName} • {modeAr[b.mode]}{b.seriesId && <> • <span className="badge">ضمن باقة · خصم {b.packageDiscountPercent}%</span></>}</p>
      <dl className="facts">
        <div><dt>الموعد</dt><dd>{formatWhen(b.startUtc)}</dd></div>
        {b.couponDiscount ? <div><dt>خصم الكوبون{b.couponCode ? ` (${b.couponCode})` : ""}</dt><dd>−{formatMoney(b.couponDiscount, b.currency)}</dd></div> : null}
        <div><dt>الإجمالي</dt><dd>{formatMoney(b.total, b.currency)}</dd></div>
      </dl>
      {b.status === "PendingPayment" && b.expiresAtUtc && <p className="hint">ينتهي الحجز إن لم تدفع قبل {formatWhen(b.expiresAtUtc)}</p>}
      {b.startCode && ["Confirmed", "InProgress"].includes(b.status) && (
        <p>رمز بدء الحصة: <strong dir="ltr">{b.startCode}</strong> <span className="hint">أعطه للمدرس عند بدء الحصة المنزلية.</span></p>
      )}
      {reasonAr(b.statusReason) && <p className="hint">{reasonAr(b.statusReason)}</p>}
      {b.refundAmount != null && b.refundAmount > 0 && <p className="hint">المبلغ المسترد: {formatMoney(b.refundAmount, b.currency)}</p>}
      <ErrorNote error={error} />
      {fakePaymentId && (
        <div className="notice">
          <p>بوابة الدفع التجريبية: لا مال حقيقي ولا صفحة دفع في هذا الوضع.</p>
          <button className="primary" disabled={busy} onClick={simulatePaid}>محاكاة الدفع (تطوير فقط)</button>
        </div>
      )}
      {b.status === "InProgress" && <p className="hint">{b.teacherEnded ? "أنهى المدرس الحصة. أكّد اكتمالها لتُصرف مستحقاته ويمكنك تقييمه (وإلا تكتمل تلقائيًا بعد 24 ساعة)." : "الحصة جارية. يظهر زر التأكيد بعد أن ينهي المدرس الحصة."}</p>}
      <div className="action-bar">
        {b.status === "PendingPayment" && <button className="primary" disabled={busy} onClick={pay}>ادفع الآن</button>}
        {b.status === "InProgress" && <button disabled={busy || !b.teacherEnded} onClick={confirmDone}>أؤكد اكتمال الحصة</button>}
        {canJoinMeeting(b.mode, b.status) && <MeetingButton bookingId={b.id} />}
        {canReportNoShow(b) && <NoShowButton bookingId={b.id} reporter="student" onDone={onChange} mode={b.mode} joined={b.viewerJoined} endUtc={b.endUtc} />}
        {(canChat(b.status) || ["Completed", "Disputed"].includes(b.status)) && <ChatSection bookingId={b.id} status={b.status} />}
        {["Confirmed", "InProgress", "Completed", "Disputed"].includes(b.status) && <Link className="btn-link inline-action" to={`/bookings/${b.id}/receipt`}>عرض الإيصال</Link>}
        {b.status === "Confirmed" && <CalendarButton bookingId={b.id} />}
        {b.status === "Confirmed" && <RescheduleSection bookingId={b.id} teacherId={b.teacherId} mode={b.mode} onChanged={onChange} />}
        {b.status === "Completed" && <button onClick={() => setPanel(panel === "review" ? null : "review")}>قيّم المدرس</button>}
        {b.status === "Completed" && <button onClick={() => setPanel(panel === "dispute" ? null : "dispute")}>أبلغ عن مشكلة</button>}
        {cancellable && <button className="cancel-btn" disabled={busy} onClick={askCancel}>إلغاء الحجز</button>}
      </div>
      {panel === "review" && <ReviewForm bookingId={b.id} onDone={() => {}} />}
      {panel === "dispute" && <DisputeForm bookingId={b.id} onDone={() => { setPanel(null); onChange(); }} />}
      {b.status === "Completed" && <LessonNoteSection bookingId={b.id} canWrite={false} />}
      {["Disputed", "Completed", "Cancelled"].includes(b.status) && <DisputeView bookingId={b.id} />}
    </li>
  );
}

type Entry = { kind: "single"; b: Booking } | { kind: "series"; id: string; items: Booking[] };

/** يجمع حجوزات الباقة الواحدة (seriesId) في عنصر واحد، ويُبقي الحجوزات العادية كما هي بترتيبها. */
export function groupBookings(items: Booking[]): Entry[] {
  const out: Entry[] = [];
  const seen = new Map<string, Extract<Entry, { kind: "series" }>>();
  for (const b of items) {
    if (!b.seriesId) { out.push({ kind: "single", b }); continue; }
    let g = seen.get(b.seriesId);
    if (!g) { g = { kind: "series", id: b.seriesId, items: [] }; seen.set(b.seriesId, g); out.push(g); }
    g.items.push(b);
  }
  for (const g of seen.values()) g.items.sort((x, y) => x.startUtc.localeCompare(y.startUtc));
  return out;
}

export function PackageGroup({ items, highlight, renderItem, footer }: { items: Booking[]; highlight?: string; renderItem: (b: Booking) => ReactNode; footer?: ReactNode }) {
  const first = items[0];
  const counts = new Map<string, number>();
  for (const b of items) counts.set(b.status, (counts.get(b.status) ?? 0) + 1);
  const summary = [...counts].map(([st, n]) => `${n} ${bookingStatusAr[st as Booking["status"]] ?? st}`).join(" · ");
  return (
    <li className="card package-group">
      <details open={items.some(b => b.id === highlight)}>
        <summary>
          <strong>باقة {items.length} حصص — {first.subjectNameAr} — {first.stageNameAr}</strong>
          <span className="meta">مع {first.teacherDisplayName} • {modeAr[first.mode]} • <span className="badge">خصم {first.packageDiscountPercent}%</span></span>
          <span className="meta">{summary}</span>
        </summary>
        <ul className="cards bookings">
          {items.map(renderItem)}
        </ul>
      </details>
      {footer && <div className="group-footer">{footer}</div>}
    </li>
  );
}

const PAGE_SIZE = 10;
const CUSTOMER_FILTERS = [
  { value: "all", label: "الكل" }, { value: "PendingTeacherApproval", label: "بانتظار الموافقة" }, { value: "PendingPayment", label: "بانتظار الدفع" },
  { value: "Confirmed", label: "مؤكدة" }, { value: "InProgress", label: "جارية" }, { value: "Completed", label: "مكتملة" },
  { value: "Disputed", label: "قيد النزاع" }, { value: "Cancelled", label: "ملغاة" }
];

export function Bookings() {
  const highlight = (useLocation().state as { highlight?: string } | null)?.highlight;
  const q = useListQuery({ status: "all" }, { status: CUSTOMER_FILTERS.map(o => o.value) });
  const status = q.values.status;
  const r = useLoad(() => get<Paged<Booking>>(`/bookings/me?pageSize=${PAGE_SIZE}&page=${q.page}${status === "all" ? "" : `&status=${status}`}`), [q.page, status], { live: true });
  const [params, setParams] = useSearchParams();
  const back = params.get("payment");
  // عودة من صفحة الدفع: التأكيد يصل من المزود خلال لحظات، فنُحدّث القائمة بعد قليل مرتين
  useEffect(() => {
    if (!back) return;
    const t1 = setTimeout(r.reload, 3000), t2 = setTimeout(r.reload, 10000);
    return () => { clearTimeout(t1); clearTimeout(t2); };
  }, [back]); // eslint-disable-line react-hooks/exhaustive-deps
  return (
    <Page title="حجوزاتي" lead="تابع حالة حجوزاتك وادفع وانضم للحصص من هنا.">
      {back && (
        <div className="notice" role="status">
          <p>{back === "cancelled" ? "لم تكتمل عملية الدفع. حجزك ما زال بانتظار الدفع ضمن المهلة، ويمكنك المحاولة مرة أخرى." : "عدنا من صفحة الدفع. يصل تأكيد الدفع خلال لحظات وتتحدث حالة الحجز تلقائيًا."}</p>
          <button className="link" onClick={() => setParams({}, { replace: true })}>إخفاء</button>
        </div>
      )}
      <FilterChips label="تصفية الحجوزات حسب الحالة" value={status} options={CUSTOMER_FILTERS} onChange={v => q.update({ status: v })} />
      <ErrorNote error={r.error} />
      {r.loading && !r.data && <Loading />}
      {r.data?.items.length === 0 && <Empty>{status === "all" ? "لا توجد حجوزات بعد. ابحث عن مدرس واحجز أول حصة." : "لا حجوزات بهذه الحالة."}</Empty>}
      <ul className="cards bookings">
        {r.data && groupBookings(r.data.items).map(e => e.kind === "single"
          ? <BookingRow key={e.b.id} b={e.b} highlight={e.b.id === highlight} onChange={r.reload} />
          : <PackageGroup key={e.id} items={e.items} highlight={highlight} renderItem={b => <BookingRow key={b.id} b={b} highlight={b.id === highlight} onChange={r.reload} />} />)}
      </ul>
      <Pager data={r.data} page={q.page} pageSize={PAGE_SIZE} onPage={p => q.update({ page: p })} />
    </Page>
  );
}
