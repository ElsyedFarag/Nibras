import { useEffect, useState, type FormEvent } from "react";
import { get, put } from "../api";
import { formatWhen } from "../labels";
import type { LessonNote } from "../types";
import { ErrorNote, useLoad } from "../ui";
import { useFeedback } from "../feedback";

/** ملخص الحصة والواجب بعد اكتمالها: المدرس يكتبه ويعدّله، والطالب/ولي الأمر يقرؤه فقط (ولا يظهر له شيء قبل أن يُكتب). */
export function LessonNoteSection({ bookingId, canWrite }: { bookingId: string; canWrite: boolean }) {
  const fb = useFeedback();
  const n = useLoad(() => get<LessonNote | undefined>(`/bookings/${bookingId}/lesson-note`), [bookingId]);
  const [editing, setEditing] = useState(false);
  const [summary, setSummary] = useState("");
  const [homework, setHomework] = useState("");
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);
  const note = n.data && n.data.summary ? n.data : null;

  useEffect(() => { if (note) { setSummary(note.summary); setHomework(note.homework ?? ""); } }, [note]);

  async function save(e: FormEvent) {
    e.preventDefault(); setBusy(true); setError(null);
    try { await put(`/bookings/${bookingId}/lesson-note`, { summary: summary.trim(), homework: homework.trim() }); setEditing(false); fb.success("حُفظ ملخص الحصة والواجب."); n.reload(); }
    catch (err) { setError(err); } finally { setBusy(false); }
  }

  if (n.loading) return null;
  if (n.error) return <ErrorNote error={n.error} />;
  if (!note && !canWrite) return null;

  if (canWrite && (editing || !note)) {
    return (
      <form className="notice" onSubmit={save} aria-label="ملخص الحصة">
        <strong>ملخص الحصة والواجب</strong>
        <label>ماذا درسنا؟
          <textarea value={summary} onChange={e => setSummary(e.target.value)} rows={3} maxLength={2000} required />
        </label>
        <label>الواجب (اختياري)
          <textarea value={homework} onChange={e => setHomework(e.target.value)} rows={2} maxLength={2000} />
        </label>
        <ErrorNote error={error} />
        <div className="actions">
          <button className="primary" disabled={busy || summary.trim().length < 10}>حفظ الملخص</button>
          {note && <button type="button" onClick={() => setEditing(false)}>إلغاء</button>}
        </div>
      </form>
    );
  }

  return (
    <div className="notice lesson-note">
      <strong>ملخص الحصة</strong>
      <p>{note!.summary}</p>
      {note!.homework && <p><strong>الواجب:</strong> {note!.homework}</p>}
      <small>آخر تحديث: {formatWhen(note!.updatedAtUtc)}</small>
      {canWrite && <div className="actions"><button type="button" onClick={() => setEditing(true)}>تعديل الملخص</button></div>}
    </div>
  );
}
