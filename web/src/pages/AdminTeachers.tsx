import { useState } from "react";
import { get, post } from "../api";
import { docStatusAr, docTypeAr, formatWhen, modeAr, formatMoney } from "../labels";
import type { Paged, PendingTeacher, TeacherForReview } from "../types";
import { Empty, ErrorNote, Page, useLoad, StatusPill, Busy } from "../ui";
import { useFeedback } from "../feedback";
import { Pager } from "../pager";

function Review({ id, onDone }: { id: string; onDone: () => void }) {
  const fb = useFeedback();
  const d = useLoad(() => get<TeacherForReview>(`/admin/teachers/${id}`), [id]);
  const [reason, setReason] = useState("");
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);

  async function decide(decision: "Approve" | "Reject" | "Suspend") {
    if (decision !== "Approve" && !(await fb.confirm({
      title: decision === "Reject" ? "رفض ملف المدرس؟" : "إيقاف المدرس؟",
      message: decision === "Reject" ? "سيُبلَّغ المدرس بالرفض والسبب." : "سيُخفى المدرس من البحث وتُراجع حجوزاته المؤكدة يدويًا.",
      confirmText: decision === "Reject" ? "رفض" : "إيقاف", tone: "danger" }))) return;
    setBusy(true); setError(null);
    try {
      await post(`/admin/teachers/${id}/decision`, { decision, reason: reason.trim() || null });
      fb.success(decision === "Approve" ? "اعتُمد المدرس وصار ظاهرًا للطلاب." : decision === "Reject" ? "رُفض الملف وأُبلغ المدرس." : "أُوقف المدرس.");
      onDone();
    }
    catch (e) { setError(e); } finally { setBusy(false); }
  }
  async function openDoc(docId: string) {
    setError(null);
    try {
      const r = await get<{ url: string }>(`/admin/documents/${docId}/download-url`);
      window.open(r.url, "_blank", "noopener"); // الرابط موقّع ومؤقت؛ يمر عبر الوكيل بنفس الأصل
    } catch (e) { setError(e); }
  }

  const t = d.data;
  return (
    <div className="card">
      <button className="link" onClick={onDone}>رجوع للقائمة</button>
      <ErrorNote error={d.error} /><Busy load={d} />
      {t && (
        <>
          <h2>{t.displayName}</h2>
          <p className="meta">الاسم القانوني: {t.legalName} • المؤهل: {t.qualification} • {modeAr[t.lessonModes]}</p>
          <p>{t.bio}</p>
          <h3>العروض</h3>
          {t.offers.length === 0 ? <Empty>لا عروض.</Empty> : (
            <div className="table-wrap">
              <table>
                <thead><tr><th>المادة</th><th>المرحلة</th><th>النمط</th><th>السعر</th><th>المدة</th></tr></thead>
                <tbody>{t.offers.map(o => <tr key={o.id}><td>{o.subjectNameAr}</td><td>{o.stageNameAr}</td><td>{modeAr[o.mode]}</td><td>{formatMoney(o.price, o.currency)}</td><td>{o.durationMinutes} د</td></tr>)}</tbody>
              </table>
            </div>
          )}
          <h3>المستندات</h3>
          {t.documents.length === 0 ? <Empty>لم يرفع المدرس مستندات.</Empty> : (
            <div className="table-wrap">
              <table>
                <thead><tr><th>المستند</th><th>الحالة</th><th>تاريخ الرفع</th><th></th></tr></thead>
                <tbody>{t.documents.map(x => (
                  <tr key={x.id}>
                    <td>{docTypeAr[x.documentType] ?? x.documentType}</td>
                    <td><StatusPill tone={x.status === "Approved" ? "ok" : x.status === "Rejected" ? "bad" : "warn"}>{docStatusAr[x.status] ?? x.status}</StatusPill></td>
                    <td>{formatWhen(x.uploadedAtUtc)}</td>
                    <td><button className="link" onClick={() => openDoc(x.id)}>عرض</button></td>
                  </tr>
                ))}</tbody>
              </table>
            </div>
          )}
          <label>سبب القرار (مطلوب للرفض والإيقاف)
            <textarea rows={2} value={reason} onChange={e => setReason(e.target.value)} />
          </label>
          <ErrorNote error={error} />
          <div className="actions">
            <button className="primary" disabled={busy} onClick={() => decide("Approve")}>اعتماد</button>
            <button disabled={busy || !reason.trim()} onClick={() => decide("Reject")}>رفض</button>
            <button className="danger" disabled={busy || !reason.trim()} onClick={() => decide("Suspend")}>إيقاف</button>
          </div>
          <p className="hint">كل قرار وعرض مستند يُسجَّل في سجل التدقيق.</p>
        </>
      )}
    </div>
  );
}

const PAGE_SIZE = 15;

export function AdminTeachers() {
  const [page, setPage] = useState(1);
  const list = useLoad(() => get<Paged<PendingTeacher>>(`/admin/teachers/pending?pageSize=${PAGE_SIZE}&page=${page}`), [page], { live: ["admin"] });
  const [open, setOpen] = useState<string | null>(null);
  if (open) return <Page title="مراجعة مدرس" lead="راجع بيانات المدرس ومستنداته ثم اتخذ قرارك مع ذكر السبب."><Review id={open} onDone={() => { setOpen(null); list.reload(); }} /></Page>;
  return (
    <Page title="مراجعة المدرسين" lead="المدرسون بانتظار الاعتماد ووثائقهم.">
      <ErrorNote error={list.error} /><Busy load={list} />
      {list.data?.items.length === 0 && <Empty>لا توجد ملفات بانتظار المراجعة.</Empty>}
      <ul className="cards">
        {list.data?.items.map(t => (
          <li key={t.userId} className="card">
            <h2><button className="link" onClick={() => setOpen(t.userId)}>{t.displayName}</button></h2>
            <p className="meta">{t.reviewType === "NewProfile" ? "ملف جديد" : "طلب تعديل"}{t.waitingSinceUtc && <> • بانتظار منذ {formatWhen(t.waitingSinceUtc)}</>}</p>
          </li>
        ))}
      </ul>
      <Pager data={list.data} page={page} pageSize={PAGE_SIZE} onPage={setPage} />
    </Page>
  );
}
