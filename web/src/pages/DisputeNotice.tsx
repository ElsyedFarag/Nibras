import { useState, type FormEvent } from "react";
import { ApiError, get, post } from "../api";
import { disputeDecisionAr, disputeReasonAr, formatMoney } from "../labels";
import type { Dispute } from "../types";
import { ErrorNote, useLoad } from "../ui";

const appealAr: Record<string, string> = {
  Pending: "الاستئناف قيد المراجعة", Upheld: "أُيّد القرار بعد الاستئناف", Overturned: "قُبل الاستئناف، وستراجع المالية الأثر"
};

/** حالة نزاع الحجز لطرفيه، مع استئناف القرار مرة واحدة خلال المهلة (FR-LSN-07). لا يظهر شيء إن لم يكن للحجز نزاع. */
export function DisputeView({ bookingId }: { bookingId: string }) {
  const d = useLoad(() => get<Dispute>(`/bookings/${bookingId}/disputes`), [bookingId]);
  const [open, setOpen] = useState(false);
  const [reason, setReason] = useState("");
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);

  if (d.error instanceof ApiError && d.error.status === 404) return null;
  if (d.error) return <ErrorNote error={d.error} />;
  const x = d.data;
  if (!x || !x.id) return null;

  async function appeal(e: FormEvent) {
    e.preventDefault(); setBusy(true); setError(null);
    try { await post(`/bookings/${bookingId}/disputes/appeal`, { reason: reason.trim() }); setOpen(false); setReason(""); d.reload(); }
    catch (err) { setError(err); } finally { setBusy(false); }
  }

  return (
    <div className="notice">
      <p><strong>{x.status === "Open" ? "النزاع قيد المراجعة" : "تم البتّ في النزاع"}</strong> — {disputeReasonAr[x.reason] ?? x.reason}</p>
      {x.decision && <p>القرار: {disputeDecisionAr[x.decision]}{x.refundAmount != null && <> ({formatMoney(x.refundAmount)})</>}</p>}
      {x.decisionNote && <p className="hint">{x.decisionNote}</p>}
      {x.appealStatus && <p><strong>{appealAr[x.appealStatus]}</strong>{x.appealNote && <span className="hint"> — {x.appealNote}</span>}</p>}
      {x.canAppeal && !open && <button onClick={() => setOpen(true)}>استأنف القرار</button>}
      {open && (
        <form onSubmit={appeal} className="form">
          <label>سبب الاستئناف
            <textarea value={reason} minLength={10} maxLength={1000} onChange={e => setReason(e.target.value)} required />
          </label>
          <p className="hint">يُستأنف القرار مرة واحدة فقط، ويراجعه مدير غير من أصدره.</p>
          <ErrorNote error={error} />
          <div className="actions">
            <button className="primary" disabled={busy}>إرسال الاستئناف</button>
            <button type="button" onClick={() => setOpen(false)}>تراجع</button>
          </div>
        </form>
      )}
    </div>
  );
}
