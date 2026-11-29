import { useState, type FormEvent } from "react";
import { ApiError, download, get, post, put, qs } from "../api";
import { CalendarButton } from "./CalendarButton";
import { LessonNoteSection } from "./LessonNote";
import { bookingStatusAr, dayAr, docStatusAr, docTypeAr, formatMoney, formatWhen, languageAr, modeAr, payoutStatusAr, verificationAr } from "../labels";
import type { AvailabilityRule, Booking, City, Earnings, Day, District, LessonMode, MyTeacherProfile, Paged, Review, Stage, Subject, TeacherQuality, Wallet } from "../types";
import { RescheduleSection } from "./Reschedule";
import { TeacherPackages } from "./TeacherPackages";
import { useFeedback } from "../feedback";
import { ShareProfile } from "../share";
import { PackageGroup, groupBookings } from "./Bookings";
import { MeetingButton, canJoinMeeting } from "./Meeting";
import { NoShowButton, canReportNoShow } from "./NoShow";
import { ChatSection, canChat } from "./Chat";
import { DisputeView } from "./DisputeNotice";
import { FilterChips, Pager, useListQuery } from "../pager";
import { Empty, ErrorNote, Page, useLoad, Loading, StatusPill, errorMessage, Busy } from "../ui";

/** 404 من /teacher/* يعني: المدرس لم ينشئ ملفه بعد (الخادم لا يُنشئه عند التسجيل). */
const noProfile = (e: unknown) => e instanceof ApiError && e.status === 404;
const NeedProfile = () => <p className="empty">أنشئ ملفك أولًا من تبويب «الملف»، ثم ارجع إلى هنا.</p>;

type Tab = "bookings" | "wallet" | "earnings" | "reviews" | "profile" | "offers" | "packages" | "availability" | "areas";
const TABS: [Tab, string][] = [["bookings", "الطلبات"], ["wallet", "المحفظة"], ["earnings", "الأرباح"], ["reviews", "التقييمات"], ["profile", "الملف"], ["offers", "المواد والأسعار"], ["packages", "الباقات"], ["availability", "أوقات التوفر"], ["areas", "مناطق الخدمة"]];

export function TeacherArea() {
  const [tab, setTab] = useState<Tab>("bookings");
  return (
    <Page title="لوحة المدرس" lead="الطلبات والأرباح والتقييمات وملفك وأوقات توفرك.">
      <div className="tabs" role="tablist">
        {TABS.map(([k, label]) => (
          <button key={k} role="tab" aria-selected={tab === k} className={tab === k ? "primary" : ""} onClick={() => setTab(k)}>{label}</button>
        ))}
      </div>
      {tab === "bookings" && <TeacherBookings />}
      {tab === "wallet" && <WalletTab />}
      {tab === "earnings" && <EarningsTab />}
      {tab === "reviews" && <ReviewsTab />}
      {tab === "profile" && <ProfileTab />}
      {tab === "offers" && <OffersTab />}
      {tab === "packages" && <TeacherPackages />}
      {tab === "availability" && <AvailabilityTab />}
      {tab === "areas" && <AreasTab />}
    </Page>
  );
}

const TEACHER_PAGE_SIZE = 10;
const TEACHER_FILTERS = [
  { value: "all", label: "الكل" }, { value: "PendingTeacherApproval", label: "طلبات جديدة" }, { value: "PendingPayment", label: "بانتظار الدفع" },
  { value: "Confirmed", label: "مؤكدة" }, { value: "InProgress", label: "جارية" }, { value: "Completed", label: "مكتملة" },
  { value: "Disputed", label: "قيد النزاع" }, { value: "Cancelled", label: "ملغاة" }
];

const QUALITY_LEVEL = { Excellent: "ممتاز", Good: "جيد", NeedsWork: "يحتاج تحسينًا" } as const;

/** مؤشر الالتزام: يؤثر في ترتيب ظهورك في البحث. لا يظهر شيئًا إن تعذّر التحميل. */
export function QualityCard() {
  const q = useLoad(() => get<TeacherQuality>("/teacher/quality"), []);
  const d = q.data;
  if (!d || typeof d.score !== "number" || !(d.level in QUALITY_LEVEL)) return null;
  return (
    <section className={`card quality quality-${d.level.toLowerCase()}`} aria-label="مؤشر الالتزام">
      <h2>مؤشر التزامك: {QUALITY_LEVEL[d.level]} <span className="hint">({Math.round(d.score * 100)}%)</span></h2>
      <p className="hint">آخر {d.windowDays} يومًا: أكملت {d.completed} حصة، وألغيت {d.cancelledByMe}، وطلبات لم تردّ عليها {d.noResponse}.</p>
      <p>{d.tip}</p>
    </section>
  );
}

function TeacherBookings() {
  const q = useListQuery({ status: "all" }, { status: TEACHER_FILTERS.map(o => o.value) });
  const status = q.values.status;
  const r = useLoad(() => get<Paged<Booking>>(`/teacher/bookings?pageSize=${TEACHER_PAGE_SIZE}&page=${q.page}${status === "all" ? "" : `&status=${status}`}`), [q.page, status], { live: true });
  const [error, setError] = useState<unknown>(null);
  const [code, setCode] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const fb = useFeedback();
  const act = async (fn: () => Promise<unknown>, ok?: string) => {
    if (busy) return; // يمنع النقر المزدوج على الإجراء نفسه (قبول/بدء/إنهاء)
    setBusy(true); setError(null);
    try { await fn(); if (ok) fb.success(ok); r.reload(); } catch (e) { setError(e); fb.error(errorMessage(e)); } finally { setBusy(false); }
  };
  async function reject(id: string) {
    const yes = await fb.confirm({ title: "رفض الطلب؟", message: "سيُبلَّغ الطالب بالرفض وتُفرَّج الفترة لغيره.", tone: "danger", confirmText: "نعم، ارفض", cancelText: "تراجع" });
    if (yes) await act(() => post(`/bookings/${id}/reject`, { reason: null }), "تم رفض الطلب.");
  }

  const row = (b: Booking) => (
    <li key={b.id} className="card">
      <div className="booking-head">
        <h2>{b.subjectNameAr} — {b.stageNameAr}</h2>
        <span className={`status s-${b.status}`}>{bookingStatusAr[b.status]}</span>
      </div>
      <p className="meta">الطالب: {b.studentDisplayName} • {modeAr[b.mode]}{b.seriesId && <> • <span className="badge">ضمن باقة · خصم {b.packageDiscountPercent}%</span></>}</p>
      <dl className="facts">
        <div><dt>الموعد</dt><dd>{formatWhen(b.startUtc)}</dd></div>
        <div><dt>سعر الحصة</dt><dd>{formatMoney(b.price, b.currency)}</dd></div>
      </dl>
      {b.status === "Confirmed" && <p className="hint">يمكن بدء الحصة قبل موعدها بـ15 دقيقة فقط، وحتى نهايتها.</p>}
      {b.status === "InProgress" && b.teacherEnded && <p className="hint">سجّلت إنهاء الحصة. بانتظار تأكيد الطالب (أو تكتمل تلقائيًا بعد 24 ساعة).</p>}
      <div className="action-bar">
        {b.status === "PendingTeacherApproval" && <button className="primary" disabled={busy} onClick={() => act(() => post(`/bookings/${b.id}/accept`), "تم قبول الطلب، سيدفع الطالب لتأكيد الحجز.")}>قبول</button>}
        {b.status === "Confirmed" && b.mode === "Home" && (
          <input className="start-code" aria-label="رمز بدء الحصة" placeholder="رمز البدء من الطالب" dir="ltr" value={code[b.id] ?? ""}
            onChange={e => setCode(c => ({ ...c, [b.id]: e.target.value }))} />
        )}
        {b.status === "Confirmed" && <button className="primary" disabled={busy} onClick={() => act(() => post(`/bookings/${b.id}/start`, { startCode: b.mode === "Home" ? code[b.id] ?? "" : null }), "بدأت الحصة. وفّقكما الله.")}>بدء الحصة</button>}
        {b.status === "InProgress" && !b.teacherEnded && <button className="primary" disabled={busy} onClick={() => act(() => post(`/bookings/${b.id}/complete`), "سُجّل إنهاء الحصة وينتظر تأكيد الطالب.")}>إنهاء الحصة</button>}
        {canJoinMeeting(b.mode, b.status) && <MeetingButton bookingId={b.id} />}
        {canReportNoShow(b) && <NoShowButton bookingId={b.id} reporter="teacher" onDone={r.reload} mode={b.mode} joined={b.viewerJoined} endUtc={b.endUtc} />}
        {(canChat(b.status) || ["Completed", "Disputed"].includes(b.status)) && <ChatSection bookingId={b.id} status={b.status} />}
        {b.status === "Confirmed" && <CalendarButton bookingId={b.id} />}
        {b.status === "Confirmed" && <RescheduleSection bookingId={b.id} teacherId={b.teacherId} mode={b.mode} onChanged={r.reload} />}
        {b.status === "PendingTeacherApproval" && <button className="cancel-btn" disabled={busy} onClick={() => reject(b.id)}>رفض</button>}
      </div>
      {b.status === "Completed" && <LessonNoteSection bookingId={b.id} canWrite />}
      {["Disputed", "Completed", "Cancelled"].includes(b.status) && <DisputeView bookingId={b.id} />}
    </li>
  );

  return (
    <>
      <QualityCard />
      <FilterChips label="تصفية الطلبات حسب الحالة" value={status} options={TEACHER_FILTERS} onChange={v => q.update({ status: v })} />
      <ErrorNote error={r.error ?? error} />
      {r.loading && !r.data && <Loading />}
      {r.data?.items.length === 0 && <Empty>{status === "all" ? "لا توجد طلبات حجز بعد." : "لا طلبات بهذه الحالة."}</Empty>}
      <ul className="cards bookings">
        {r.data && groupBookings(r.data.items).map(e => {
          if (e.kind === "single") return row(e.b);
          const pending = e.items.filter(x => x.status === "PendingTeacherApproval");
          return (
            <PackageGroup key={e.id} items={e.items} renderItem={row} footer={pending.length > 1 && (
              <button className="primary" disabled={busy} onClick={() => act(async () => {
                for (const x of pending) await post(`/bookings/${x.id}/accept`);
              }, "تم قبول كل حصص الباقة.")}>قبول كل حصص الباقة ({pending.length})</button>
            )} />
          );
        })}
      </ul>
      <Pager data={r.data} page={q.page} pageSize={TEACHER_PAGE_SIZE} onPage={p => q.update({ page: p })} />
    </>
  );
}

const earningStateAr: Record<string, string> = { holding: "قيد الاحتجاز", available: "متاح للصرف", in_payout: "ضمن دفعة", paid: "مصروف" };

function WalletTab() {
  const w = useLoad(() => get<Wallet>("/teacher/wallet"), [], { live: ["booking", "notification"] });
  const [holder, setHolder] = useState("");
  const [iban, setIban] = useState("");
  const [editing, setEditing] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const d = w.data;

  async function saveBank(ev: FormEvent) {
    ev.preventDefault();
    setBusy(true); setError(null); setNotice(null);
    try {
      await put("/teacher/wallet/bank-account", { holderName: holder.trim(), iban: iban.trim() });
      setIban(""); setEditing(false); setNotice("تم حفظ حسابك البنكي."); w.reload();
    } catch (e) { setError(e); } finally { setBusy(false); }
  }
  async function withdraw() {
    setBusy(true); setError(null); setNotice(null);
    try {
      await post("/teacher/wallet/withdraw");
      setNotice("وصل طلب السحب إلى الإدارة المالية وسيُحوَّل المبلغ إلى حسابك بعد الاعتماد."); w.reload();
    } catch (e) { setError(e); } finally { setBusy(false); }
  }

  if (w.loading && !d) return <Loading />;
  if (noProfile(w.error)) return <NeedProfile />;
  return (
    <>
      <ErrorNote error={w.error ?? error} />
      {notice && <p role="status" className="notice">{notice}</p>}
      {d && (
        <>
          <ul className="cards grid">
            <li className="card"><strong>{formatMoney(d.available, d.currency)}</strong><p className="meta">رصيدك المتاح للسحب</p></li>
            <li className="card"><strong>{formatMoney(d.holding, d.currency)}</strong><p className="meta">قيد الاحتجاز</p></li>
            <li className="card"><strong>{formatMoney(d.inPayout, d.currency)}</strong><p className="meta">طلبات سحب قيد التحويل</p></li>
            <li className="card"><strong>{formatMoney(d.paid, d.currency)}</strong><p className="meta">إجمالي ما حُوِّل إليك</p></li>
          </ul>

          <div className="actions">
            <button className="primary" disabled={!d.canWithdraw || busy} onClick={withdraw}>سحب الرصيد المتاح</button>
          </div>
          {!d.bankAccount && <p className="hint">أضف حسابك البنكي أولًا لتتمكن من السحب.</p>}
          {d.bankAccount?.status === "Pending" && <p className="hint">حسابك البنكي قيد التوثيق من الإدارة المالية، ويمكنك السحب بعد اعتماده.</p>}
          {d.bankAccount?.status === "Rejected" && <p role="alert" className="hint">لم يُعتمد حسابك البنكي{d.bankAccount.reviewNote ? `: ${d.bankAccount.reviewNote}` : ""}. صحّح البيانات وأعد الحفظ.</p>}
          {d.bankAccount && d.available <= 0 && <p className="hint">لا يوجد رصيد متاح الآن. يصبح الربح متاحًا بعد {d.holdHours} ساعة من اكتمال الحصة.</p>}
          {d.bankAccount && d.available > 0 && d.available < d.minPayoutAmount && (
            <p className="hint">الحد الأدنى للسحب {formatMoney(d.minPayoutAmount, d.currency)}.</p>
          )}

          <section className="card">
            <h2>الحساب البنكي</h2>
            {d.bankAccount && !editing ? (
              <>
                <p>{d.bankAccount.holderName} {d.bankAccount.status && <StatusPill tone={d.bankAccount.status === "Verified" ? "ok" : d.bankAccount.status === "Rejected" ? "bad" : "warn"}>{d.bankAccount.status === "Verified" ? "موثّق" : d.bankAccount.status === "Rejected" ? "مرفوض" : "قيد التوثيق"}</StatusPill>}</p>
                <p dir="ltr" className="meta">{d.bankAccount.ibanMasked}</p>
                <button type="button" onClick={() => { setHolder(d.bankAccount!.holderName); setEditing(true); }}>تعديل الحساب</button>
              </>
            ) : (
              <form onSubmit={saveBank} className="form">
                <label>اسم صاحب الحساب
                  <input value={holder} onChange={ev => setHolder(ev.target.value)} maxLength={120} required />
                </label>
                <label>رقم الآيبان (IBAN)
                  <input value={iban} onChange={ev => setIban(ev.target.value)} dir="ltr" inputMode="text" autoComplete="off" placeholder="SA00 0000 0000 0000 0000 0000" required />
                </label>
                <p className="hint">يُحفظ مشفّرًا ولا يظهر كاملًا بعد الحفظ. استخدم أرقامًا إنجليزية.</p>
                <button className="primary" disabled={busy}>حفظ الحساب</button>
                {editing && <button type="button" onClick={() => { setEditing(false); setIban(""); }}>إلغاء</button>}
              </form>
            )}
          </section>

          <h2>سجل طلبات السحب</h2>
          {d.payouts.length === 0 ? <Empty>لا طلبات سحب بعد.</Empty> : (
            <div className="table-wrap">
              <table>
                <thead><tr><th>التاريخ</th><th>المبلغ</th><th>الحالة</th><th>مرجع التحويل</th></tr></thead>
                <tbody>
                  {d.payouts.map(p => (
                    <tr key={p.id}>
                      <td>{formatWhen(p.requestedAtUtc)}</td>
                      <td>{formatMoney(p.amount, p.currency)}</td>
                      <td><span className={`pill ${p.status === "Paid" ? "ok" : p.status === "Failed" ? "bad" : "warn"}`}>{payoutStatusAr[p.status] ?? p.status}</span></td>
                      <td dir="ltr">{p.providerReference ?? "—"}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
          <p className="hint">التحويل البنكي تنفّذه الإدارة المالية وتسجّل مرجعه هنا. يُحتجز الربح {d.holdHours} ساعة بعد اكتمال الحصة لحماية الطرفين.</p>
        </>
      )}
    </>
  );
}

function EarningsTab() {
  const [state, setState] = useState("");
  const [from, setFrom] = useState("");
  const [to, setTo] = useState("");
  const [dlError, setDlError] = useState<unknown>(null);
  const query = qs({ state, from, to });
  const e = useLoad(() => get<Earnings>(`/teacher/earnings${query}`), [query]);
  const d = e.data;
  const exportCsv = async () => { setDlError(null); try { await download(`/teacher/earnings/export${query}`, "nibras-earnings.csv"); } catch (err) { setDlError(err); } };
  return (
    <>
      <ErrorNote error={e.error ?? dlError} />
      <div className="inline-filters" role="search" aria-label="تصفية الأرباح">
        <label>الحالة
          <select value={state} onChange={ev => setState(ev.target.value)}>
            <option value="">الكل</option>
            {Object.entries(earningStateAr).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
          </select>
        </label>
        <label>من تاريخ<input type="date" value={from} onChange={ev => setFrom(ev.target.value)} /></label>
        <label>إلى تاريخ<input type="date" value={to} onChange={ev => setTo(ev.target.value)} /></label>
        <button type="button" onClick={exportCsv}>تصدير CSV</button>
      </div>
      {d && (
        <>
          <ul className="cards grid">
            <li className="card"><strong>{formatMoney(d.holding, d.currency)}</strong><p className="meta">قيد الاحتجاز</p></li>
            <li className="card"><strong>{formatMoney(d.available, d.currency)}</strong><p className="meta">متاح للصرف</p></li>
            <li className="card"><strong>{formatMoney(d.inPayout, d.currency)}</strong><p className="meta">ضمن دفعة قيد التحويل</p></li>
            <li className="card"><strong>{formatMoney(d.paid, d.currency)}</strong><p className="meta">مصروف</p></li>
          </ul>
          {d.items.length === 0 ? <Empty>لا أرباح تطابق التصفية. تظهر أرباح كل حصة بعد اكتمالها.</Empty> : (
            <div className="table-wrap">
              <table>
                <thead><tr><th>التاريخ</th><th>المبلغ</th><th>الحالة</th></tr></thead>
                <tbody>
                  {d.items.map((i, k) => (
                    <tr key={k}>
                      <td>{formatWhen(i.recognizedAtUtc)}</td>
                      <td>{formatMoney(i.amount, d.currency)}</td>
                      <td><span className={`pill ${i.state === "paid" ? "ok" : i.state === "holding" ? "warn" : ""}`}>{earningStateAr[i.state] ?? i.state}</span></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
          <p className="hint">يُحتجز المبلغ مدة قصيرة بعد اكتمال الحصة لحماية الطرفين، ثم يصبح متاحًا للصرف.</p>
        </>
      )}
    </>
  );
}

function ReviewRow({ r, onChange }: { r: Review; onChange: () => void }) {
  const [mode, setMode] = useState<"reply" | "report" | null>(null);
  const [text, setText] = useState("");
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);
  async function send() {
    setBusy(true); setError(null);
    try {
      if (mode === "reply") await post(`/reviews/${r.id}/reply`, { text: text.trim() });
      else await post(`/reviews/${r.id}/report`, { reason: text.trim() });
      setMode(null); setText(""); onChange();
    } catch (e) { setError(e); } finally { setBusy(false); }
  }
  return (
    <li className="card">
      <p><strong>{r.rating} من 5</strong> — {r.authorDisplayName}</p>
      {r.comment && <p>{r.comment}</p>}
      {r.teacherReply && <p className="meta">ردك: {r.teacherReply}</p>}
      <div className="actions">
        {!r.teacherReply && <button onClick={() => setMode(mode === "reply" ? null : "reply")}>رد</button>}
        <button onClick={() => setMode(mode === "report" ? null : "report")}>أبلغ عن مخالفة</button>
      </div>
      {mode && (
        <div className="notice">
          <label>{mode === "reply" ? "ردك (مرة واحدة ولا يُعدَّل)" : "سبب البلاغ"}
            <textarea rows={2} value={text} maxLength={500} onChange={e => setText(e.target.value)} />
          </label>
          <ErrorNote error={error} />
          <button className="primary" disabled={busy || text.trim().length < (mode === "reply" ? 2 : 3)} onClick={send}>
            {mode === "reply" ? "إرسال الرد" : "إرسال البلاغ"}
          </button>
        </div>
      )}
    </li>
  );
}

function ReviewsTab() {
  const p = useLoad(() => get<MyTeacherProfile>("/teacher/profile"), []);
  const id = p.data?.userId;
  const [page, setPage] = useState(1);
  const r = useLoad(() => (id ? get<Paged<Review>>(`/teachers/${id}/reviews?pageSize=10&page=${page}`) : Promise.resolve(null)), [id, page]);
  if (p.error) return noProfile(p.error) ? <NeedProfile /> : <><ErrorNote error={p.error} /><Busy load={p} /></>;
  return (
    <>
      <ErrorNote error={r.error} /><Busy load={r} />
      {r.data && r.data.items.length === 0 && <Empty>لا تقييمات بعد.</Empty>}
      <ul className="cards">{r.data?.items.map(x => <ReviewRow key={x.id} r={x} onChange={r.reload} />)}</ul>
      <Pager data={r.data} page={page} pageSize={10} onPage={setPage} />
      <p className="hint">البلاغ يراجعه فريق الدعم؛ التقييم المخالف يُخفى ولا يُحذف.</p>
    </>
  );
}

function ProfileTab() {
  const p = useLoad(() => get<MyTeacherProfile>("/teacher/profile"), []);
  const [f, setF] = useState<{ displayName: string; legalName: string; bio: string; experience: string; qualification: string; languages: string[]; lessonModes: LessonMode } | null>(null);
  const [error, setError] = useState<unknown>(null);
  const [saved, setSaved] = useState(false);
  const isNew = noProfile(p.error);
  const blank = { displayName: "", legalName: "", bio: "", experience: "", qualification: "", languages: ["ar"], lessonModes: "Online" as LessonMode };
  const cur = f ?? (p.data ? {
    displayName: p.data.displayName, legalName: p.data.legalName, bio: p.data.bio, experience: p.data.experience,
    qualification: p.data.qualification, languages: p.data.languages.map(l => l.toLowerCase()), lessonModes: p.data.lessonModes
  } : isNew ? blank : null);
  const set = (k: string, v: string) => { setSaved(false); setF({ ...cur!, [k]: v } as NonNullable<typeof f>); };
  const toggleLang = (code: string) => {
    setSaved(false);
    const has = cur!.languages.includes(code);
    setF({ ...cur!, languages: has ? cur!.languages.filter(l => l !== code) : [...cur!.languages, code] });
  };

  async function save(e: FormEvent) {
    e.preventDefault(); setError(null);
    try {
      await put("/teacher/profile", cur);
      setSaved(true); setF(null); p.reload();
    } catch (err) { setError(err); }
  }
  const act = async (path: string) => { setError(null); try { await post(path); p.reload(); } catch (e) { setError(e); } };

  return (
    <>
      {!isNew && <><ErrorNote error={p.error} /><Busy load={p} /></>}
      {isNew && <p className="hint">لم تنشئ ملفك بعد. املأ البيانات واحفظها، ثم أكمل المواد والتوفر وأرسل الملف للمراجعة.</p>}
      {cur && (
        <>
          {p.data && <p>الحالة: <strong>{verificationAr[p.data.status]}</strong>{p.data.isPublished ? " • ظاهر في البحث" : " • غير ظاهر في البحث"}</p>}
          {p.data?.statusReason && <p className="hint">{p.data.statusReason}</p>}
          {p.data && p.data.submitBlockers.length > 0 && (
            <div className="notice"><p>قبل إرسال الملف للمراجعة:</p><ul>{p.data.submitBlockers.map(b => <li key={b}>{b}</li>)}</ul></div>
          )}
          <form onSubmit={save} className="form cols">
            <label>الاسم المعروض<input value={cur.displayName} onChange={e => set("displayName", e.target.value)} required /></label>
            <label>الاسم القانوني (لا يظهر للطلاب)<input value={cur.legalName} onChange={e => set("legalName", e.target.value)} required /></label>
            <label className="wide">نبذة<textarea rows={4} value={cur.bio} onChange={e => set("bio", e.target.value)} required /></label>
            <label>الخبرة<input value={cur.experience} onChange={e => set("experience", e.target.value)} /></label>
            <label>المؤهل<input value={cur.qualification} onChange={e => set("qualification", e.target.value)} required /></label>
            <fieldset className="slots wide">
              <legend>لغات التدريس</legend>
              {Object.entries(languageAr).map(([code, name]) => (
                <label key={code} className="slot">
                  <input type="checkbox" checked={cur.languages.includes(code)} onChange={() => toggleLang(code)} />{name}
                </label>
              ))}
            </fieldset>
            <label>نمط الحصص
              <select value={cur.lessonModes} onChange={e => set("lessonModes", e.target.value)}>
                <option value="Online">عن بُعد</option><option value="Home">منزلي</option><option value="Both">الاثنان</option>
              </select>
            </label>
            <ErrorNote error={error} />
            <button className="primary">حفظ الملف</button>{saved && <span role="status" className="hint"> تم الحفظ</span>}
          </form>
          {p.data && <div className="actions">
            {(p.data.status === "Draft" || p.data.status === "Rejected") &&
              <button disabled={p.data.submitBlockers.length > 0} onClick={() => act("/teacher/profile/submit")}>أرسل للمراجعة</button>}
            {p.data.status === "Approved" && !p.data.isPublished && <button className="primary" onClick={() => act("/teacher/profile/publish")}>أظهر ملفي في البحث</button>}
            {p.data.status === "Approved" && p.data.isPublished && <button onClick={() => act("/teacher/profile/unpublish")}>أخفِ ملفي</button>}
          </div>}
          {p.data && p.data.status === "Approved" && p.data.isPublished && <ShareProfile teacherId={p.data.userId} name={p.data.displayName} />}
          {p.data && <DocumentsSection docs={p.data.documents ?? []} onChange={p.reload} />}
        </>
      )}
    </>
  );
}

type OfferDraft = { subjectId: number; stageId: number; mode: LessonMode; price: number; durationMinutes: number };

function OffersTab() {
  const p = useLoad(() => get<MyTeacherProfile>("/teacher/profile"), []);
  const subjects = useLoad(() => get<Subject[]>("/subjects"), []);
  const stages = useLoad(() => get<Stage[]>("/education-stages"), []);
  const blank = { subjectId: "", stageId: "", mode: "Online", price: "100", duration: "60" };
  const [n, setN] = useState(blank);
  const [editing, setEditing] = useState<number | null>(null);
  const [error, setError] = useState<unknown>(null);
  const [notice, setNotice] = useState("");

  // المدرس المعتمد: تعديل المواد يُحفظ كطلب تغيير بانتظار الإدارة، فنعرض القائمة المقترحة ونبني عليها (وإلا ضاعت إضافة سابقة).
  const pendingOffers = p.data?.pendingChange?.payload.offers ?? null;
  const toDraft = (o: { subjectId: number; stageId: number; mode: LessonMode; price: number; durationMinutes: number }): OfferDraft =>
    ({ subjectId: o.subjectId, stageId: o.stageId, mode: o.mode, price: o.price, durationMinutes: o.durationMinutes });
  const list: OfferDraft[] = (pendingOffers ?? p.data?.offers ?? []).map(toDraft);
  const nameOf = (id: number, arr?: { id: number; nameAr: string }[] | null) => arr?.find(x => x.id === id)?.nameAr ?? "—";

  async function replace(offers: OfferDraft[], done: string) {
    setError(null); setNotice("");
    try {
      await put("/teacher/subjects", { offers });
      setN(blank); setEditing(null);
      setNotice(p.data?.status === "Approved" ? "حُفظ التعديل وأُرسل لموافقة الإدارة؛ يبقى عرضك الحالي منشورًا حتى الاعتماد." : done);
      p.reload();
    } catch (e) { setError(e); }
  }
  const draft = (): OfferDraft => ({
    subjectId: Number(n.subjectId), stageId: Number(n.stageId), mode: n.mode as LessonMode, price: Number(n.price), durationMinutes: Number(n.duration)
  });
  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (editing === null) replace([...list, draft()], "تمت إضافة المادة.");
    else replace(list.map((o, i) => (i === editing ? draft() : o)), "تم تعديل العرض.");
  };
  const edit = (i: number) => {
    const o = list[i];
    setEditing(i); setNotice("");
    setN({ subjectId: String(o.subjectId), stageId: String(o.stageId), mode: o.mode, price: String(o.price), duration: String(o.durationMinutes) });
  };

  return (
    <>
      {noProfile(p.error) ? <NeedProfile /> : <><ErrorNote error={p.error} /><Busy load={p} /></>}
      {pendingOffers && <div className="notice" role="status">تعديلاتك على المواد بانتظار موافقة الإدارة. القائمة أدناه هي المقترحة، وعروضك المنشورة الحالية تبقى كما هي حتى الاعتماد.</div>}
      {notice && <p role="status" className="hint">{notice}</p>}
      {p.data && list.length === 0 && <Empty>لم تضف مادة بعد. أضف أول عرض من النموذج أدناه.</Empty>}
      <ul className="cards">
        {list.map((o, i) => (
          <li key={`${o.subjectId}-${o.stageId}-${o.mode}-${i}`} className="card">
            <h2>{nameOf(o.subjectId, subjects.data)} — {nameOf(o.stageId, stages.data)}{pendingOffers && <span className="badge">مقترح</span>}</h2>
            <p className="meta">{modeAr[o.mode]} • {formatMoney(o.price, "SAR")} • {o.durationMinutes} دقيقة</p>
            <div className="actions">
              <button className="link" onClick={() => edit(i)}>تعديل</button>
              <button className="link" onClick={() => replace(list.filter((_, j) => j !== i), "تم حذف العرض.")}>حذف</button>
            </div>
          </li>
        ))}
      </ul>
      {p.data && <h2>{editing === null ? "إضافة عرض" : "تعديل العرض"}</h2>}
      {p.data && <form onSubmit={submit} className="form cols">
        <label>المادة<select value={n.subjectId} onChange={e => setN({ ...n, subjectId: e.target.value })} required>
          <option value="">اختر</option>{subjects.data?.map(s => <option key={s.id} value={s.id}>{s.nameAr}</option>)}</select></label>
        <label>المرحلة<select value={n.stageId} onChange={e => setN({ ...n, stageId: e.target.value })} required>
          <option value="">اختر</option>{stages.data?.map(s => <option key={s.id} value={s.id}>{s.nameAr}</option>)}</select></label>
        <label>النمط<select value={n.mode} onChange={e => setN({ ...n, mode: e.target.value })}>
          <option value="Online">عن بُعد</option><option value="Home">منزلي</option></select></label>
        <label>السعر (ر.س)<input type="number" min="1" step="1" value={n.price} onChange={e => setN({ ...n, price: e.target.value })} required /></label>
        <label>المدة (دقيقة)<select value={n.duration} onChange={e => setN({ ...n, duration: e.target.value })}>
          {[30, 45, 60, 90, 120].map(d => <option key={d} value={d}>{d}</option>)}</select></label>
        <ErrorNote error={error} />
        <div className="actions">
          <button className="primary">{editing === null ? "إضافة" : "حفظ التعديل"}</button>
          {editing !== null && <button type="button" onClick={() => { setEditing(null); setN(blank); }}>إلغاء التعديل</button>}
        </div>
      </form>}
    </>
  );
}

const DAYS: Day[] = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];

/** ينسخ قواعد يوم إلى أيام أخرى دون تكرار قاعدة مطابقة (نفس البداية والنهاية والنمط) في اليوم الهدف. */
export function copyDayRules<T extends { dayOfWeek: string; startLocal: string; endLocal: string; mode: string }>(rules: T[], from: string, to: string[]): T[] {
  const source = rules.filter(x => x.dayOfWeek === from);
  const added: T[] = [];
  for (const day of to) {
    if (day === from) continue;
    for (const x of source) {
      const exists = [...rules, ...added].some(y => y.dayOfWeek === day && y.startLocal === x.startLocal && y.endLocal === x.endLocal && y.mode === x.mode);
      if (!exists) added.push({ ...x, dayOfWeek: day, id: undefined } as T);
    }
  }
  return added;
}

function AvailabilityTab() {
  const fb = useFeedback();
  const [copyFrom, setCopyFrom] = useState("");
  const [copyTo, setCopyTo] = useState<string[]>([]);
  const r = useLoad(() => get<AvailabilityRule[]>("/teacher/availability-rules"), []);
  const [n, setN] = useState({ day: "Sunday", start: "16:00", end: "20:00", slot: "60", buffer: "0", mode: "Online" });
  const [error, setError] = useState<unknown>(null);

  const toInput = (x: AvailabilityRule) => ({
    dayOfWeek: x.dayOfWeek, startLocal: x.startLocal, endLocal: x.endLocal, slotMinutes: x.slotMinutes,
    bufferMinutes: x.bufferMinutes, mode: x.mode, validFrom: x.validFrom, validTo: x.validTo
  });
  async function replace(rules: unknown[]) { setError(null); try { await put("/teacher/availability-rules", { rules }); r.reload(); return true; } catch (e) { setError(e); return false; } }
  const daysWithRules = DAYS.filter(d => r.data?.some(x => x.dayOfWeek === d));
  const source = daysWithRules.includes(copyFrom as Day) ? copyFrom : daysWithRules[0] ?? "";
  async function copyDay() {
    const added = copyDayRules(r.data ?? [], source, copyTo);
    if (added.length === 0) { fb.info("كل الأيام المختارة فيها هذه الأوقات بالفعل."); return; }
    if (await replace([...(r.data ?? []), ...added].map(toInput))) { fb.success(`نُسخت ${added.length} فترة إلى ${copyTo.length} ${copyTo.length === 1 ? "يوم" : "أيام"}.`); setCopyTo([]); }
  }
  const add = (e: FormEvent) => {
    e.preventDefault();
    replace([...(r.data ?? []).map(toInput), {
      dayOfWeek: n.day, startLocal: `${n.start}:00`, endLocal: `${n.end}:00`, slotMinutes: Number(n.slot),
      bufferMinutes: Number(n.buffer), mode: n.mode, validFrom: null, validTo: null
    }]);
  };

  return (
    <>
      <p className="hint">الأوقات بالتوقيت المحلي. تُولَّد الفترات تلقائيًا من هذه القواعد للأسابيع القادمة.</p>
      {noProfile(r.error) ? <NeedProfile /> : <><ErrorNote error={r.error} /><Busy load={r} /></>}
      {r.data?.length === 0 && <Empty>لا توجد أوقات بعد. أضف أول فترة من النموذج أدناه.</Empty>}
      <ul className="cards">
        {r.data?.map(x => (
          <li key={x.id} className="card">
            <h2>{dayAr[x.dayOfWeek]} {x.startLocal.slice(0, 5)}–{x.endLocal.slice(0, 5)}</h2>
            <p className="meta">{modeAr[x.mode]} • حصص {x.slotMinutes} دقيقة{x.bufferMinutes > 0 && <> • فاصل {x.bufferMinutes}</>}</p>
            <button className="link" onClick={() => replace((r.data ?? []).filter(y => y.id !== x.id).map(toInput))}>حذف</button>
          </li>
        ))}
      </ul>
      {r.data && daysWithRules.length > 0 && (
        <fieldset className="card copy-day">
          <legend>نسخ أوقات يوم إلى أيام أخرى</legend>
          <label>انسخ أوقات
            <select value={source} onChange={e => { setCopyFrom(e.target.value); setCopyTo([]); }}>{daysWithRules.map(d => <option key={d} value={d}>{dayAr[d]}</option>)}</select>
          </label>
          <div className="day-picks" role="group" aria-label="الأيام الهدف">
            {DAYS.filter(d => d !== source).map(d => (
              <label key={d} className="row"><input type="checkbox" checked={copyTo.includes(d)} onChange={() => setCopyTo(c => c.includes(d) ? c.filter(x => x !== d) : [...c, d])} /> {dayAr[d]}</label>
            ))}
          </div>
          <button type="button" className="primary" disabled={copyTo.length === 0} onClick={copyDay}>نسخ</button>
        </fieldset>
      )}
      {r.data && <h2>إضافة فترة</h2>}
      {r.data && <form onSubmit={add} className="form cols">
        <label>اليوم<select value={n.day} onChange={e => setN({ ...n, day: e.target.value })}>{DAYS.map(d => <option key={d} value={d}>{dayAr[d]}</option>)}</select></label>
        <label>من<input type="time" value={n.start} onChange={e => setN({ ...n, start: e.target.value })} required /></label>
        <label>إلى<input type="time" value={n.end} onChange={e => setN({ ...n, end: e.target.value })} required /></label>
        <label>طول الحصة (دقيقة)<select value={n.slot} onChange={e => setN({ ...n, slot: e.target.value })}>{[30, 45, 60, 90, 120].map(d => <option key={d} value={d}>{d}</option>)}</select></label>
        <label>فاصل بين الحصص (دقيقة)<input type="number" min="0" max="60" value={n.buffer} onChange={e => setN({ ...n, buffer: e.target.value })} /></label>
        <label>النمط<select value={n.mode} onChange={e => setN({ ...n, mode: e.target.value })}><option value="Online">عن بُعد</option><option value="Home">منزلي</option></select></label>
        <ErrorNote error={error} />
        <button className="primary">إضافة</button>
      </form>}
    </>
  );
}

const DOC_TYPES = ["NationalIdOrIqama", "Qualification", "CriminalRecord", "Other"] as const;

function DocumentsSection({ docs, onChange }: { docs: NonNullable<MyTeacherProfile["documents"]>; onChange: () => void }) {
  const [type, setType] = useState<string>("NationalIdOrIqama");
  const [file, setFile] = useState<File | null>(null);
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);

  async function upload(e: FormEvent) {
    e.preventDefault();
    if (!file) return;
    setBusy(true); setError(null);
    try {
      const form = new FormData();
      form.append("documentType", type);
      form.append("file", file);
      await post("/teacher/documents", form);
      setFile(null); (e.target as HTMLFormElement).reset(); onChange();
    } catch (err) { setError(err); } finally { setBusy(false); }
  }

  return (
    <>
      <h2>المستندات</h2>
      {docs.length === 0 && <Empty>لم ترفع مستندات بعد.</Empty>}
      <ul>{docs.map(d => (
        <li key={d.id}>{docTypeAr[d.documentType] ?? d.documentType}
          <StatusPill tone={d.status === "Approved" ? "ok" : d.status === "Rejected" ? "bad" : "warn"}>{docStatusAr[d.status] ?? d.status}</StatusPill>
          {d.rejectionReason && <span className="hint">({d.rejectionReason})</span>}</li>
      ))}</ul>
      <form onSubmit={upload} className="form">
        <label>نوع المستند
          <select value={type} onChange={e => setType(e.target.value)}>
            {DOC_TYPES.map(t => <option key={t} value={t}>{docTypeAr[t]}</option>)}
          </select>
        </label>
        <label>الملف (PDF أو JPG أو PNG، حتى 5 ميجابايت)
          <input type="file" accept=".pdf,.jpg,.jpeg,.png,application/pdf,image/jpeg,image/png" onChange={e => setFile(e.target.files?.[0] ?? null)} required />
        </label>
        <ErrorNote error={error} />
        <button className="primary" disabled={busy || !file}>{busy ? "جارٍ الرفع…" : "رفع المستند"}</button>
      </form>
      <p className="hint">المستندات تُحفظ في تخزين خاص ولا يراها الطلاب، وتُراجع من فريق الاعتماد.</p>
    </>
  );
}

function AreasTab() {
  const p = useLoad(() => get<MyTeacherProfile>("/teacher/profile"), []);
  const cities = useLoad(() => get<City[]>("/cities"), []);
  const [cityId, setCityId] = useState("");
  const districts = useLoad(() => (cityId ? get<District[]>(`/cities/${cityId}/districts`) : Promise.resolve([] as District[])), [cityId]);
  const [districtId, setDistrictId] = useState("");
  const [fee, setFee] = useState("0");
  const [error, setError] = useState<unknown>(null);

  const areas = p.data?.serviceAreas ?? [];
  const toInput = (a: { districtId: number; travelFee: number; isActive: boolean }) => ({ districtId: a.districtId, travelFee: a.travelFee, isActive: a.isActive });
  async function replace(list: ReturnType<typeof toInput>[]) {
    setError(null);
    try { await put("/teacher/service-areas", { areas: list }); p.reload(); } catch (e) { setError(e); }
  }
  const add = (e: FormEvent) => {
    e.preventDefault();
    const rest = areas.filter(a => a.districtId !== Number(districtId)).map(toInput);
    replace([...rest, { districtId: Number(districtId), travelFee: Number(fee), isActive: true }]);
  };

  return (
    <>
      <p className="hint">الأحياء التي تقبل الحصص المنزلية فيها، ورسوم التنقل لكل حي (ر.س). لازمة فقط إن اخترت نمط «منزلي» أو «الاثنان».</p>
      {noProfile(p.error) ? <NeedProfile /> : <><ErrorNote error={p.error} /><Busy load={p} /></>}
      {p.data && areas.length === 0 && <Empty>لم تضف أحياء بعد.</Empty>}
      <ul className="cards">
        {areas.map(a => (
          <li key={a.districtId} className="card">
            <h2>{a.districtNameAr}</h2>
            <p className="meta">رسوم التنقل: {formatMoney(a.travelFee)}</p>
            <button className="link" onClick={() => replace(areas.filter(x => x.districtId !== a.districtId).map(toInput))}>حذف</button>
          </li>
        ))}
      </ul>
      {p.data && (
        <form onSubmit={add} className="form">
          <label>المدينة
            <select value={cityId} onChange={e => { setCityId(e.target.value); setDistrictId(""); }} required>
              <option value="">اختر</option>{cities.data?.map(c => <option key={c.id} value={c.id}>{c.nameAr}</option>)}
            </select>
          </label>
          <label>الحي
            <select value={districtId} onChange={e => setDistrictId(e.target.value)} required disabled={!cityId}>
              <option value="">اختر</option>{districts.data?.map(d => <option key={d.id} value={d.id}>{d.nameAr}</option>)}
            </select>
            {cityId && districts.data?.length === 0 && <small className="hint">لا توجد أحياء لهذه المدينة بعد. يضيفها المدير من «الأحياء».</small>}
          </label>
          <label>رسوم التنقل (ر.س)<input type="number" min="0" step="1" value={fee} onChange={e => setFee(e.target.value)} required /></label>
          <ErrorNote error={error} />
          <button className="primary">إضافة الحي</button>
        </form>
      )}
    </>
  );
}
