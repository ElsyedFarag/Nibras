import { useState } from "react";
import { post } from "../api";
import type { BookingStatus, LessonMode } from "../types";
import { errorMessage } from "../ui";
import { useFeedback } from "../feedback";

export interface MeetingAccess { url: string; opensAtUtc: string; expiresAtUtc: string; joinedAs: string }

/** الأونلاين فقط، من التأكيد حتى بعد الحصة؛ الخادم يحدّد نافذة الظهور (قبل الموعد بـ 15 دقيقة) ويرفض خارجها. */
export const canJoinMeeting = (mode: LessonMode, status: BookingStatus) =>
  mode === "Online" && (status === "Confirmed" || status === "InProgress" || status === "Completed");

/** دخول الحصة الأونلاين (FR-ONL): يطلب الرابط من الخادم عند الضغط فقط، فيُسجَّل دخولك. */
export function MeetingButton({ bookingId }: { bookingId: string }) {
  const fb = useFeedback();
  const [busy, setBusy] = useState(false);
  const [url, setUrl] = useState<string | null>(null);

  async function join() {
    setBusy(true);
    try {
      const r = await post<MeetingAccess>(`/bookings/${bookingId}/meeting/join`);
      setUrl(r.url);
      window.open(r.url, "_blank", "noopener,noreferrer");
    } catch (e) { fb.error(errorMessage(e)); } finally { setBusy(false); }
  }

  return (
    <div className="inline-action">
      <button className="primary" disabled={busy} onClick={join}>دخول الحصة الأونلاين</button>
      {url && <p className="hint">إن لم تفتح النافذة: <a href={url} target="_blank" rel="noopener noreferrer" dir="ltr">رابط الحصة</a></p>}
    </div>
  );
}
