import { useState, type FormEvent } from "react";
import { del, get, post, put } from "../api";
import { formatMoney, modeAr } from "../labels";
import type { LessonMode, MyTeacherProfile, Package } from "../types";
import { Empty, ErrorNote, Loading, useLoad, errorMessage } from "../ui";
import { useFeedback } from "../feedback";

const SESSIONS = [3, 4, 5, 6, 8, 10, 12];
const DISCOUNTS = [5, 10, 15, 20, 25, 30];

/** تبويب «الباقات» للمدرس: حزم حصص بخصم. لا رصيد ولا مال؛ تُحجز الحصص كحجوزات عادية بسعر مخفّض. */
export function TeacherPackages() {
  const pk = useLoad(() => get<Package[]>("/teacher/packages"), []);
  const prof = useLoad(() => get<MyTeacherProfile>("/teacher/profile"), []);
  const offers = prof.data?.offers ?? [];
  const [offerIdx, setOfferIdx] = useState("0");
  const [mode, setMode] = useState<LessonMode>("Online");
  const [sessions, setSessions] = useState("4");
  const [discount, setDiscount] = useState("10");
  const [error, setError] = useState<unknown>(null);
  const fb = useFeedback();

  const offer = offers[Number(offerIdx)];
  const modeOptions: LessonMode[] = !offer ? [] : offer.mode === "Both" ? ["Online", "Home"] : [offer.mode];
  const effectiveMode: LessonMode = modeOptions.includes(mode) ? mode : (modeOptions[0] ?? "Online");

  async function create(e: FormEvent) {
    e.preventDefault();
    if (!offer) return;
    setError(null);
    try {
      await post("/teacher/packages", {
        subjectId: offer.subjectId, stageId: offer.stageId, mode: effectiveMode,
        sessions: Number(sessions), discountPercent: Number(discount), isActive: true
      });
      fb.success("أُضيفت الباقة وصارت ظاهرة للطلاب بعد اعتماد ملفك ونشره.", { title: "تمت إضافة الباقة" });
      pk.reload();
    } catch (err) { setError(err); fb.error(errorMessage(err)); }
  }

  async function toggle(p: Package) {
    setError(null);
    try {
      await put(`/teacher/packages/${p.id}`, {
        subjectId: p.subjectId, stageId: p.stageId, mode: p.mode, sessions: p.sessions, discountPercent: p.discountPercent, isActive: !p.isActive
      });
      fb.info(p.isActive ? "أُوقفت الباقة وأُخفيت عن الطلاب." : "فُعّلت الباقة.");
      pk.reload();
    } catch (err) { setError(err); fb.error(errorMessage(err)); }
  }

  async function remove(p: Package) {
    const yes = await fb.confirm({
      title: "حذف الباقة؟", tone: "danger", confirmText: "نعم، احذفها", cancelText: "تراجع",
      message: "لا يتأثر الطلاب الذين حجزوا منها سابقًا؛ تبقى حجوزاتهم بأسعارها."
    });
    if (!yes) return;
    setError(null);
    try { await del(`/teacher/packages/${p.id}`); fb.success("حُذفت الباقة."); pk.reload(); } catch (err) { setError(err); fb.error(errorMessage(err)); }
  }

  return (
    <>
      <p className="notice">الباقة خصم على عدة حصص يحجزها الطالب معًا. كل حصة تصلك كطلب عادي وتُقبل وتُدفع وتُسترد وفق السياسة المعتادة، بسعر الحصة بعد الخصم.</p>
      <ErrorNote error={pk.error ?? error} />
      {pk.loading && !pk.data && <Loading />}
      {pk.data?.length === 0 && <Empty>لا توجد باقات بعد. أنشئ أول باقة من النموذج أدناه.</Empty>}
      <ul className="cards">
        {pk.data?.map(p => (
          <li key={p.id} className="card">
            <h2>{p.sessions} حصص — {p.subjectNameAr} — {p.stageNameAr} {!p.isActive && <span className="badge">موقوفة</span>}</h2>
            <p className="meta">{modeAr[p.mode]} • {p.durationMinutes} دقيقة • خصم {p.discountPercent}%</p>
            <p>السعر للحصة {formatMoney(p.pricePerSession, p.currency)} بدل {formatMoney(p.listPricePerSession, p.currency)} • الإجمالي {formatMoney(p.total, p.currency)}</p>
            <div className="actions">
              <button className="link" onClick={() => toggle(p)}>{p.isActive ? "إيقاف" : "تفعيل"}</button>
              <button className="link" onClick={() => remove(p)}>حذف</button>
            </div>
          </li>
        ))}
      </ul>
      <h2>إضافة باقة</h2>
      {offers.length === 0 && <Empty>أضف مادة وسعرًا من تبويب «المواد والأسعار» أولًا (وتنتظر اعتماد الإدارة).</Empty>}
      {offers.length > 0 && (
        <form onSubmit={create} className="form cols card">
          <label className="wide">العرض
            <select value={offerIdx} onChange={e => setOfferIdx(e.target.value)}>
              {offers.map((o, i) => <option key={i} value={i}>{o.subjectNameAr} — {o.stageNameAr} — {modeAr[o.mode]} — {formatMoney(o.price, o.currency)}</option>)}
            </select>
          </label>
          {modeOptions.length > 1 && (
            <label>النمط
              <select value={effectiveMode} onChange={e => setMode(e.target.value as LessonMode)}>
                {modeOptions.map(m => <option key={m} value={m}>{modeAr[m]}</option>)}
              </select>
            </label>
          )}
          <label>عدد الحصص
            <select value={sessions} onChange={e => setSessions(e.target.value)}>{SESSIONS.map(n => <option key={n} value={n}>{n}</option>)}</select>
          </label>
          <label>الخصم
            <select value={discount} onChange={e => setDiscount(e.target.value)}>{DISCOUNTS.map(n => <option key={n} value={n}>{n}%</option>)}</select>
          </label>
          {offer && <p className="hint wide">سيدفع الطالب {formatMoney(Math.round(offer.price * (100 - Number(discount))) / 100, offer.currency)} للحصة بدل {formatMoney(offer.price, offer.currency)}</p>}
          <button className="primary">إضافة الباقة</button>
        </form>
      )}
    </>
  );
}
