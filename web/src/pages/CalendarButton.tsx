import { download } from "../api";
import { errorMessage } from "../ui";
import { useFeedback } from "../feedback";

/** تنزيل ملف .ics لحصة مؤكدة ليُضاف إلى تقويم الجوال أو الحاسوب. */
export function CalendarButton({ bookingId }: { bookingId: string }) {
  const fb = useFeedback();
  async function save() {
    try { await download(`/bookings/${bookingId}/calendar.ics`, "nibras-lesson.ics"); }
    catch (e) { fb.error(errorMessage(e)); }
  }
  return (
    <div className="inline-action">
      <button type="button" onClick={save}>إضافة للتقويم</button>
    </div>
  );
}
