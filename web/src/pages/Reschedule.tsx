import { useState } from "react";
import { get, post, qs } from "../api";
import { formatWhen } from "../labels";
import type { LessonMode, RescheduleRequest, Slot } from "../types";
import { ErrorNote, errorMessage, useLoad } from "../ui";
import { useFeedback } from "../feedback";

const statusAr: Record<string, string> = {
  Pending: "بانتظار الرد", Approved: "تمت الموافقة", Rejected: "مرفوض", Withdrawn: "سُحب", Expired: "انتهت مهلته", Cancelled: "أُلغي"
};

function Propose({ bookingId, teacherId, mode, onDone }: { bookingId: string; teacherId: string; mode: LessonMode; onDone: () => void }) {
  const fb = useFeedback();
  // الحصة المنزلية: نمرّر حيّ الحجز ليتحقق الخادم من بقائه ضمن مناطق خدمة المدرس
  const slots = useLoad(async () => {
    let districtId: number | undefined;
    if (mode === "Home") {
      const detail = await get<{ location?: { districtId: number } | null }>(`/bookings/${bookingId}`);
      districtId = detail.location?.districtId;
    }
    return get<Slot[]>(`/teachers/${teacherId}/availability${qs({ mode, districtId })}`);
  }, [bookingId, teacherId, mode]);
  const [slotId, setSlotId] = useState("");
  const [reason, setReason] = useState("");
  const [busy, setBusy] = useState(false);
  async function submit() {
    setBusy(true);
    try { await post(`/bookings/${bookingId}/reschedule-requests`, { proposedSlotId: slotId, reason: reason.trim() || null }); fb.success("أُرسل طلب إعادة الجدولة للطرف الآخر."); onDone(); }
    catch (e) { fb.error(errorMessage(e)); } finally { setBusy(false); }
  }
  return (
    <div>
      <ErrorNote error={slots.error} />
      {slots.data && slots.data.length === 0 && <p className="hint">لا فترات متاحة حاليًا عند هذا المدرس.</p>}
      {slots.data && slots.data.length > 0 && (
        <label>الموعد المقترح
          <select value={slotId} onChange={e => setSlotId(e.target.value)}>
            <option value="">اختر موعدًا</option>
            {slots.data.map(s => <option key={s.slotId} value={s.slotId}>{formatWhen(s.startUtc)}</option>)}
          </select>
        </label>
      )}
      <label>السبب (اختياري)<input value={reason} maxLength={300} onChange={e => setReason(e.target.value)} /></label>
      <button className="primary" disabled={busy || !slotId} onClick={submit}>إرسال الطلب</button>
    </div>
  );
}

/** إعادة الجدولة (FR-BKG-11): يقترح أحد الطرفين فترة جديدة ويوافق عليها الآخر. */
export function RescheduleSection({ bookingId, teacherId, mode, onChanged }: { bookingId: string; teacherId: string; mode: LessonMode; onChanged: () => void }) {
  const [open, setOpen] = useState(false);
  return (
    <div className={open ? undefined : "inline-action"}>
      <button onClick={() => setOpen(o => !o)}>{open ? "إخفاء إعادة الجدولة" : "إعادة الجدولة"}</button>
      {open && <Panel bookingId={bookingId} teacherId={teacherId} mode={mode} onChanged={onChanged} />}
    </div>
  );
}

function Panel({ bookingId, teacherId, mode, onChanged }: { bookingId: string; teacherId: string; mode: LessonMode; onChanged: () => void }) {
  const fb = useFeedback();
  const list = useLoad(() => get<RescheduleRequest[]>(`/bookings/${bookingId}/reschedule-requests`), [bookingId]);
  const act = async (path: string, body?: unknown) => {
    if (path.endsWith("/reject") && !(await fb.confirm({ title: "رفض طلب إعادة الجدولة؟", message: "سيبقى الحجز في موعده الحالي.", confirmText: "رفض", tone: "warning" }))) return;
    try {
      await post(`/bookings/${bookingId}/reschedule-requests/${path}`, body ?? {});
      fb.success(path.endsWith("/approve") ? "تمت الموافقة وانتقل الحجز للموعد الجديد." : path.endsWith("/reject") ? "رُفض الطلب." : "سُحب الطلب.");
      list.reload(); onChanged();
    }
    catch (e) { fb.error(errorMessage(e)); }
  };
  const pending = list.data?.find(r => r.status === "Pending");
  return (
    <div className="notice">
      <ErrorNote error={list.error} />
      {list.data?.map(r => (
        <div key={r.id}>
          <p>
            {r.requestedByMe ? "طلبك" : "طلب من الطرف الآخر"}: من {formatWhen(r.originalStartUtc)} إلى <strong>{formatWhen(r.proposedStartUtc)}</strong> — {statusAr[r.status] ?? r.status}
          </p>
          {r.reason && <p className="hint">{r.reason}</p>}
          {r.status === "Pending" && (
            <div className="actions">
              {r.canRespond && <>
                <button className="primary" onClick={() => act(`${r.id}/approve`)}>موافقة</button>
                <button onClick={() => act(`${r.id}/reject`, { reason: null })}>رفض</button>
              </>}
              {r.requestedByMe && <button onClick={() => act(`${r.id}/withdraw`)}>سحب الطلب</button>}
            </div>
          )}
        </div>
      ))}
      {list.data && !pending && <Propose bookingId={bookingId} teacherId={teacherId} mode={mode} onDone={() => { list.reload(); onChanged(); }} />}
    </div>
  );
}
