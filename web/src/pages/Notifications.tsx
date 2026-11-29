import { useEffect, useState } from "react";
import { Link } from "react-router-dom";
import { get, post, put } from "../api";
import { categoryAr, formatWhen } from "../labels";
import type { NoticeList, NoticePrefs } from "../types";
import { Empty, ErrorNote, Page, useLoad, Busy } from "../ui";
import { disablePush, enablePush, pushState, type PushState } from "../push";
import { FilterChips, Pager } from "../pager";

function PushToggle() {
  const [state, setState] = useState<PushState | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);
  useEffect(() => { pushState().then(setState).catch(() => setState("disabled")); }, []);
  if (state === null || state === "disabled") return null;   // الميزة غير مفعّلة على الخادم: لا نعرض شيئًا
  async function toggle() {
    setBusy(true); setError(null);
    try { setState(state === "on" ? await disablePush() : await enablePush()); }
    catch (e) { setError(e); } finally { setBusy(false); }
  }
  return (
    <section className="card">
      <h2>تنبيهات على هذا الجهاز</h2>
      {state === "unsupported" && <p className="hint">متصفحك لا يدعم التنبيهات. على iPhone ثبّت نبراس على الشاشة الرئيسية أولًا ثم افتحه منها.</p>}
      {state === "denied" && <p className="hint">حظرت التنبيهات لهذا الموقع. فعّلها من إعدادات المتصفح ثم عد إلى هنا.</p>}
      {(state === "off" || state === "on") && (
        <>
          <p className="hint">{state === "on" ? "التنبيهات مفعّلة: ستصلك حتى والموقع مغلق." : "فعّلها لتصلك الحجوزات والرسائل كتنبيه على جوالك حتى والموقع مغلق."}</p>
          <ErrorNote error={error} />
          <button type="button" className={state === "on" ? "link" : "primary"} onClick={toggle} disabled={busy}>
            {state === "on" ? "إيقاف التنبيهات على هذا الجهاز" : "تفعيل التنبيهات على هذا الجهاز"}
          </button>
        </>
      )}
    </section>
  );
}

const PAGE_SIZE = 15;

export function Notifications() {
  const [filter, setFilter] = useState("all");
  const [page, setPage] = useState(1);
  const list = useLoad(() => get<NoticeList>(`/me/notifications?pageSize=${PAGE_SIZE}&page=${page}${filter === "unread" ? "&unreadOnly=true" : ""}`), [page, filter], { live: ["notification"] });
  const prefs = useLoad(() => get<NoticePrefs>("/me/notification-preferences"), []);
  const [draft, setDraft] = useState<NoticePrefs | null>(null);
  const [saved, setSaved] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const current = draft ?? prefs.data;

  const toggle = (cat: string, k: "email" | "sms") => {
    if (!current) return;
    setSaved(false);
    setDraft({ ...current, items: current.items.map(i => (i.category === cat ? { ...i, [k]: !i[k] } : i)) });
  };
  async function save() {
    if (!current) return;
    setError(null);
    try {
      const r = await put<NoticePrefs>("/me/notification-preferences", {
        items: current.items.map(i => ({ category: i.category, email: i.email, sms: i.sms }))
      });
      setDraft(r); setSaved(true);
    } catch (e) { setError(e); }
  }
  async function markAll() { await post("/me/notifications/read-all"); list.reload(); window.dispatchEvent(new Event("nibras:notifications-changed")); }
  async function markOne(id: string) { await post(`/me/notifications/${id}/read`); list.reload(); window.dispatchEvent(new Event("nibras:notifications-changed")); }

  return (
    <Page title="الإشعارات" lead="آخر التنبيهات وتفضيلات وصولها إليك.">
      <PushToggle />
      <ErrorNote error={list.error} /><Busy load={list} />
      {list.data && (
        <div className="row">
          <span>{list.data.unreadCount > 0 ? `${list.data.unreadCount} غير مقروء` : "لا إشعارات غير مقروءة"}</span>
          {list.data.unreadCount > 0 && <button className="link" onClick={markAll}>تعليم الكل كمقروء</button>}
        </div>
      )}
      <FilterChips label="تصفية الإشعارات" value={filter} onChange={v => { setFilter(v); setPage(1); }}
        options={[{ value: "all", label: "الكل" }, { value: "unread", label: "غير المقروءة" }]} />
      {list.data?.items.length === 0 && <Empty>{filter === "unread" ? "لا إشعارات غير مقروءة." : "لا توجد إشعارات حتى الآن."}</Empty>}
      <ul className="cards">
        {list.data?.items.map(n => (
          <li key={n.id} className={`card ${n.isRead ? "" : "unread"}`}>
            <h2>{n.title}</h2><p>{n.body}</p>
            <p className="meta">{formatWhen(n.createdAtUtc)}{n.bookingId && <> • <Link to="/bookings">الحجوزات</Link></>}</p>
            {!n.isRead && <button className="link" onClick={() => markOne(n.id)}>تعليم كمقروء</button>}
          </li>
        ))}
      </ul>
      <Pager data={list.data} page={page} pageSize={PAGE_SIZE} onPage={setPage} />

      <h2>تفضيلات الإشعار</h2>
      <ErrorNote error={prefs.error} /><Busy load={prefs} />
      {current && (
        <>
          <p className="hint">{current.note}</p>
          <table className="prefs">
            <thead><tr><th>الفئة</th><th>بريد</th><th>رسالة نصية</th></tr></thead>
            <tbody>
              {current.items.map(i => (
                <tr key={i.category}>
                  <td>{categoryAr[i.category]}</td>
                  <td><input type="checkbox" aria-label={`بريد — ${categoryAr[i.category]}`} checked={i.email} onChange={() => toggle(i.category, "email")} /></td>
                  <td>{i.smsAvailable
                    ? <input type="checkbox" aria-label={`رسالة نصية — ${categoryAr[i.category]}`} checked={i.sms} onChange={() => toggle(i.category, "sms")} />
                    : <span className="hint">غير متاحة</span>}</td>
                </tr>
              ))}
            </tbody>
          </table>
          <ErrorNote error={error} />
          <button className="primary" onClick={save} disabled={!draft}>حفظ التفضيلات</button>
          {saved && <span role="status" className="hint"> تم الحفظ</span>}
        </>
      )}
    </Page>
  );
}
