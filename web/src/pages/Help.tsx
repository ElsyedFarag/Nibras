import { useEffect, useMemo, useState } from "react";
import { Link, useLocation } from "react-router-dom";
import { useAuth } from "../auth";
import { HELP, searchHelp } from "../helpContent";
import { Page } from "../ui";
import { useSeo } from "../seo";

/** مركز المساعدة: بحث، تصنيفات، ومقالات يمكن مشاركة رابطها (#id). */
export function Help() {
  useSeo({ title: "مركز المساعدة", description: "إجابات عن الحجز والدفع والإلغاء والحصص المنزلية وحسابات أولياء الأمور." });
  const { user } = useAuth();
  const { hash } = useLocation();
  const [query, setQuery] = useState("");
  const [cat, setCat] = useState<string>("all");
  const [openId, setOpenId] = useState<string>(() => decodeURIComponent(hash.replace(/^#/, "")));

  useEffect(() => {
    const id = decodeURIComponent(hash.replace(/^#/, ""));
    if (!id) return;
    setOpenId(id);
    document.getElementById(id)?.scrollIntoView?.({ block: "center" });
  }, [hash]);

  const results = useMemo(() => searchHelp(query).filter(c => cat === "all" || c.id === cat), [query, cat]);
  const count = results.reduce((n, c) => n + c.items.length, 0);

  return (
    <Page title="مركز المساعدة" lead="ابحث عن إجابتك أو تصفّح حسب الموضوع." className="info faq help">
      <div className="help-search">
        <input type="search" value={query} onChange={e => setQuery(e.target.value)} placeholder="ابحث: استرداد، رمز التحقق، واجب…" aria-label="ابحث في المساعدة" />
      </div>
      <div className="help-cats" role="group" aria-label="التصنيفات">
        <button type="button" aria-pressed={cat === "all"} onClick={() => setCat("all")}>الكل</button>
        {HELP.map(c => (
          <button key={c.id} type="button" aria-pressed={cat === c.id} onClick={() => setCat(c.id)}>
            <span aria-hidden="true">{c.icon}</span> {c.title}
          </button>
        ))}
      </div>
      <p className="hint" role="status">{query.trim() ? `${count} نتيجة` : ""}</p>
      {results.map(g => (
        <section key={g.id} aria-label={g.title}>
          <h2>{g.title}</h2>
          {g.items.map(i => (
            <details key={i.id} id={i.id} open={openId === i.id || (query.trim() !== "" && count <= 3)}
              onToggle={e => { if ((e.currentTarget as HTMLDetailsElement).open) setOpenId(i.id); }}>
              <summary>{i.q}</summary>
              <p>{i.a}</p>
              <a className="help-anchor" href={`#${i.id}`}>رابط هذه الإجابة</a>
            </details>
          ))}
        </section>
      ))}
      {count === 0 && (
        <p className="empty">لا نتائج لـ «{query}». جرّب كلمات أبسط أو افتح تذكرة دعم.</p>
      )}
      <section className="info-cta">
        <h2>لم تجد إجابتك؟</h2>
        <p>افتح تذكرة دعم وسنربطها بحجزك لنرد بأسرع وقت.</p>
        <div className="actions">
          {user
            ? <Link className="button-link primary" to="/support">فتح تذكرة دعم</Link>
            : <Link className="button-link primary" to="/login">سجّل الدخول للدعم</Link>}
          <Link className="button-link" to="/contact">تواصل معنا</Link>
        </div>
      </section>
    </Page>
  );
}
