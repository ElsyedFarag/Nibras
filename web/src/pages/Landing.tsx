import { Link, useParams } from "react-router-dom";
import { TeacherAvatar } from "../avatar";
import { get, qs } from "../api";
import { formatMoney, modeAr } from "../labels";
import { useSeo } from "../seo";
import type { City, Paged, Subject, TeacherCard } from "../types";
import { Empty, ErrorNote, Loading, Page, useLoad } from "../ui";

/**
 * صفحة هبوط «مدرس {مادة} [في {مدينة}]»: نفس العنوان والوصف اللذين يحقنهما الخادم للزواحف،
 * وقائمة مدرسين فعلية من البحث العام. لا نص ثابت عن مكان بعينه؛ كل الأسماء من الكتالوج.
 */
export function Landing() {
  const { subjectId, cityId } = useParams();
  const sid = Number(subjectId), cid = cityId ? Number(cityId) : undefined;
  const subjects = useLoad(() => get<Subject[]>("/subjects"), []);
  const cities = useLoad(() => get<City[]>("/cities"), []);
  const result = useLoad(() => get<Paged<TeacherCard>>(`/teachers${qs({ subjectId: sid, cityId: cid, sort: "RatingDesc", pageSize: 12 })}`), [sid, cid]);

  const subject = subjects.data?.find(s => s.id === sid);
  const city = cid ? cities.data?.find(c => c.id === cid) : undefined;
  const ready = !!subjects.data && (!cid || !!cities.data);
  const unknown = ready && (!subject || (cid !== undefined && !city));

  const h1 = subject ? `مدرس ${subject.nameAr}${city ? ` في ${city.nameAr}` : ""}` : "مدرسون";
  useSeo({
    title: `${h1} | نبراس`,
    description: subject ? `ابحث عن مدرس ${subject.nameAr}${city ? ` في ${city.nameAr}` : ""}: قارن التقييمات والأسعار واحجز حصتك بدفع محمي.` : undefined,
    noindex: unknown || (result.data?.totalCount === 0)
  });

  if (unknown) return <Page title="الصفحة غير موجودة"><Empty>لم نعثر على هذه الصفحة. <Link to="/">ابحث عن مدرس</Link></Empty></Page>;

  const searchLink = `/${qs({ subjectId: sid, cityId: cid })}`;
  const total = result.data?.totalCount ?? 0;
  return (
    <Page title={h1} lead={city ? "حصص منزلية في منطقتك أو عن بُعد، مع مدرسين موثّقين ودفع محمي." : "مدرسون موثّقون، حصص منزلية أو عن بُعد، ودفع محمي."} className="landing">
      <ErrorNote error={result.error} />
      {(result.loading || !ready) && !result.data && <Loading />}
      {result.data && total === 0 && <Empty>لا يوجد مدرسون لهذا الاختيار حاليًا. <Link to="/">جرّب البحث العام</Link></Empty>}
      {total > 0 && <p className="results-head">{total} مدرس موثّق</p>}
      <ul className="cards grid">
        {result.data?.items.map(t => (
          <li key={t.id} className="card teacher-card">
            <div className="head">
              <TeacherAvatar id={t.id} name={t.displayName} has={t.hasAvatar} />
              <div>
                <h2><Link to={`/teachers/${t.id}`}>{t.displayName}</Link>{t.isVerified && <span className="badge">موثّق</span>}</h2>
                <p className="meta">{modeAr[t.modes]}</p>
              </div>
            </div>
            <p className="bio">{t.bioExcerpt}</p>
            <div className="foot-row">
              {t.ratingAverage != null ? <span className="rating">{t.ratingAverage.toFixed(1)} <small className="meta">({t.ratingCount})</small></span> : <span className="meta">بلا تقييمات بعد</span>}
              {t.minPrice != null && <span className="price"><small>من </small>{formatMoney(t.minPrice, t.currency)}</span>}
            </div>
          </li>
        ))}
      </ul>
      {total > 0 && <p><Link className="button-link primary" to={searchLink}>عرض كل النتائج مع المرشحات</Link></p>}
      {subject && city && <p><Link to={`/tutors/${sid}`}>كل مدرسي {subject.nameAr}</Link></p>}
    </Page>
  );
}
