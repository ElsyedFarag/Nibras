import { useState } from "react";
import { del, get, post, put } from "../api";
import { AnnouncementCard, audienceAr, levelAr } from "../announcements";
import { useFeedback } from "../feedback";
import { formatWhen } from "../labels";
import type { Announcement, AnnouncementAudience, AnnouncementLevel } from "../types";
import { Busy, Empty, ErrorNote, Page, useLoad } from "../ui";

/** تحويل بين قيمة حقل datetime-local (توقيت الجهاز) وUTC. */
export const toLocalInput = (utcIso: string | null) => {
  if (!utcIso) return "";
  const d = new Date(utcIso.endsWith("Z") ? utcIso : utcIso + "Z");
  const p = (n: number) => String(n).padStart(2, "0");
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}T${p(d.getHours())}:${p(d.getMinutes())}`;
};
export const fromLocalInput = (v: string) => (v ? new Date(v).toISOString() : null);

interface Draft {
  id: string | null; title: string; body: string; level: AnnouncementLevel; audience: AnnouncementAudience;
  linkUrl: string; linkLabel: string; start: string; end: string; priority: string; dismissible: boolean; isActive: boolean;
}
const blank = (): Draft => ({
  id: null, title: "", body: "", level: "Info", audience: "All", linkUrl: "", linkLabel: "",
  start: toLocalInput(new Date().toISOString()), end: "", priority: "0", dismissible: true, isActive: true
});
const fromRow = (a: Announcement): Draft => ({
  id: a.id, title: a.title, body: a.body, level: a.level, audience: a.audience, linkUrl: a.linkUrl ?? "", linkLabel: a.linkLabel ?? "",
  start: toLocalInput(a.startsAtUtc), end: toLocalInput(a.endsAtUtc), priority: String(a.priority), dismissible: a.dismissible, isActive: a.isActive
});
const body = (d: Draft) => ({
  title: d.title.trim(), body: d.body.trim(), level: d.level, audience: d.audience,
  linkUrl: d.linkUrl.trim() || null, linkLabel: d.linkUrl.trim() ? d.linkLabel.trim() : null,
  startsAtUtc: fromLocalInput(d.start) ?? new Date().toISOString(), endsAtUtc: fromLocalInput(d.end),
  isActive: d.isActive, dismissible: d.dismissible, priority: Number(d.priority) || 0
});

function status(a: Announcement): { text: string; cls: string } {
  if (!a.isActive) return { text: "متوقف", cls: "off" };
  if (a.isLive) return { text: "ساري الآن", cls: "ok" };
  return new Date(a.startsAtUtc.endsWith("Z") ? a.startsAtUtc : a.startsAtUtc + "Z") > new Date() ? { text: "مجدول", cls: "wait" } : { text: "منتهٍ", cls: "off" };
}

/** إدارة إعلانات المنصة: نص قصير بمستوى وجمهور وفترة عرض، مع معاينة فورية كما سيراها الزائر. */
export function AdminAnnouncements() {
  const fb = useFeedback();
  const list = useLoad(() => get<Announcement[]>("/admin/announcements"), []);
  const [d, setD] = useState<Draft>(blank);
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);
  const set = <K extends keyof Draft>(k: K, v: Draft[K]) => setD(x => ({ ...x, [k]: v }));
  const valid = d.title.trim().length > 0 && d.body.trim().length > 0 && (!d.linkUrl.trim() || d.linkLabel.trim().length > 0);

  async function save() {
    setError(null); setBusy(true);
    try {
      if (d.id) await put(`/admin/announcements/${d.id}`, body(d)); else await post("/admin/announcements", body(d));
      fb.success(d.id ? "حُفظ الإعلان." : "أُضيف الإعلان.");
      setD(blank()); list.reload();
    } catch (e) { setError(e); } finally { setBusy(false); }
  }
  async function toggle(a: Announcement) {
    setError(null);
    try { await put(`/admin/announcements/${a.id}`, body({ ...fromRow(a), isActive: !a.isActive })); fb.success(a.isActive ? "أُوقف الإعلان." : "فُعّل الإعلان."); list.reload(); }
    catch (e) { setError(e); }
  }
  async function remove(a: Announcement) {
    if (!(await fb.confirm({ title: "حذف الإعلان؟", message: `سيُحذف «${a.title}» نهائيًا. للإيقاف المؤقت استخدم «إيقاف».`, confirmText: "حذف", tone: "danger" }))) return;
    setError(null);
    try { await del(`/admin/announcements/${a.id}`); fb.success("حُذف الإعلان."); if (d.id === a.id) setD(blank()); list.reload(); }
    catch (e) { setError(e); }
  }

  return (
    <Page title="الإعلانات" lead="رسائل قصيرة تظهر أعلى المنصة للجمهور الذي تحدده خلال فترة معيّنة، وللزائر أن يخفيها.">
      <ErrorNote error={list.error ?? error} />
      <Busy load={list} />

      <section className="card ann-form" aria-label={d.id ? "تعديل إعلان" : "إعلان جديد"}>
        <h2>{d.id ? "تعديل الإعلان" : "إعلان جديد"}</h2>
        <div className="ann-preview" aria-label="معاينة">
          <span className="meta">المعاينة</span>
          <AnnouncementCard a={{ title: d.title || "عنوان الإعلان", body: d.body || "نص الإعلان يظهر هنا كما سيراه الزائر.", level: d.level, linkUrl: d.linkUrl || null, linkLabel: d.linkLabel || null, dismissible: d.dismissible }} preview />
        </div>
        <div className="form cols">
          <label className="wide">العنوان<input maxLength={80} value={d.title} onChange={e => set("title", e.target.value)} /></label>
          <label className="wide">النص<textarea maxLength={300} rows={2} value={d.body} onChange={e => set("body", e.target.value)} /><small className="meta">{d.body.length}/300</small></label>
          <label>المستوى
            <select value={d.level} onChange={e => set("level", e.target.value as AnnouncementLevel)}>
              {(Object.keys(levelAr) as AnnouncementLevel[]).map(k => <option key={k} value={k}>{levelAr[k]}</option>)}
            </select>
          </label>
          <label>الجمهور
            <select value={d.audience} onChange={e => set("audience", e.target.value as AnnouncementAudience)}>
              {(Object.keys(audienceAr) as AnnouncementAudience[]).map(k => <option key={k} value={k}>{audienceAr[k]}</option>)}
            </select>
          </label>
          <label>الرابط (اختياري: يبدأ بـ / أو https)<input dir="ltr" maxLength={300} value={d.linkUrl} onChange={e => set("linkUrl", e.target.value)} placeholder="/ أو https://" /></label>
          <label>نص الزر<input maxLength={40} value={d.linkLabel} onChange={e => set("linkLabel", e.target.value)} disabled={!d.linkUrl.trim()} /></label>
          <label>يبدأ<input type="datetime-local" value={d.start} onChange={e => set("start", e.target.value)} /></label>
          <label>ينتهي (اختياري)<input type="datetime-local" value={d.end} onChange={e => set("end", e.target.value)} /></label>
          <label>الأولوية (0 إلى 100، الأعلى أولًا)<input type="number" min={0} max={100} value={d.priority} onChange={e => set("priority", e.target.value)} /></label>
          <div className="checks">
            <label className="check"><input type="checkbox" checked={d.dismissible} onChange={e => set("dismissible", e.target.checked)} />يستطيع الزائر إخفاءه</label>
            <label className="check"><input type="checkbox" checked={d.isActive} onChange={e => set("isActive", e.target.checked)} />مفعّل</label>
          </div>
        </div>
        <div className="actions">
          <button className="primary" disabled={!valid || busy} onClick={save}>{d.id ? "حفظ التعديل" : "نشر الإعلان"}</button>
          {d.id && <button type="button" onClick={() => setD(blank())}>إلغاء التعديل</button>}
        </div>
      </section>

      <h2>الإعلانات</h2>
      {list.data && list.data.length === 0 && <Empty>لا إعلانات بعد.</Empty>}
      <ul className="plain ann-list">
        {list.data?.map(a => {
          const s = status(a);
          return (
            <li key={a.id} className="card">
              <div className="ann-row">
                <div>
                  <strong>{a.title}</strong> <span className={`pill ${s.cls}`}>{s.text}</span>
                  <p className="meta">{levelAr[a.level]} • {audienceAr[a.audience]} • من {formatWhen(a.startsAtUtc)}{a.endsAtUtc ? ` إلى ${formatWhen(a.endsAtUtc)}` : " بلا نهاية"} • أولوية {a.priority}</p>
                  <p>{a.body}</p>
                </div>
                <div className="actions">
                  <button className="link" onClick={() => { setD(fromRow(a)); window.scrollTo?.({ top: 0, behavior: "smooth" }); }}>تعديل</button>
                  <button className="link" onClick={() => toggle(a)}>{a.isActive ? "إيقاف" : "تفعيل"}</button>
                  <button className="link danger" onClick={() => remove(a)}>حذف</button>
                </div>
              </div>
            </li>
          );
        })}
      </ul>
    </Page>
  );
}
