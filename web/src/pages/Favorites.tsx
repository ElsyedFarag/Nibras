import { useState } from "react";
import { Link } from "react-router-dom";
import { del, get } from "../api";
import { formatMoney } from "../labels";
import type { Paged, TeacherCard } from "../types";
import { Empty, ErrorNote, Page, useLoad, errorMessage, Busy } from "../ui";
import { useFeedback } from "../feedback";
import { Pager } from "../pager";

const PAGE_SIZE = 12;

export function Favorites() {
  const fb = useFeedback();
  const [page, setPage] = useState(1);
  const r = useLoad(() => get<Paged<TeacherCard>>(`/me/favorites/teachers?pageSize=${PAGE_SIZE}&page=${page}`), [page]);
  async function remove(id: string, name: string) {
    try { await del(`/me/favorites/teachers/${id}`); fb.info(`أُزيل ${name} من المفضلة.`); r.reload(); }
    catch (e) { fb.error(errorMessage(e)); }
  }
  return (
    <Page title="المفضلة" lead="المدرسون الذين حفظتهم للرجوع إليهم.">
      <ErrorNote error={r.error} /><Busy load={r} />
      {r.data?.items.length === 0 && <Empty>لم تضف أحدًا بعد. افتح صفحة مدرس واختر «إضافة إلى المفضلة».</Empty>}
      <ul className="cards">
        {r.data?.items.map(t => (
          <li key={t.id} className="card">
            <h2><Link to={`/teachers/${t.id}`}>{t.displayName}</Link></h2>
            <p className="meta">{t.subjects.map(s => s.nameAr).join("، ")}{t.minPrice != null && <> • من {formatMoney(t.minPrice, t.currency)}</>}</p>
            <div className="actions"><button className="link" onClick={() => remove(t.id, t.displayName)}>إزالة</button></div>
          </li>
        ))}
      </ul>
      <Pager data={r.data} page={page} pageSize={PAGE_SIZE} onPage={setPage} />
    </Page>
  );
}
