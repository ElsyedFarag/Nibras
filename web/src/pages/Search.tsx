import { useEffect, useState } from "react";
import { Link, useSearchParams } from "react-router-dom";
import { TeacherAvatar } from "../avatar";
import { FireTorch } from "../FireTorch";
import { HomeSuggestions } from "./HomeSuggestions";
import { get, qs } from "../api";
import { formatMoney, formatWhen, languageAr, modeAr } from "../labels";
import type { City, Paged, Stage, Subject, TeacherCard } from "../types";
import { Empty, ErrorNote, useLoad, Loading } from "../ui";
import { track } from "../analytics";
import { FavoriteButton } from "../authui";

export function Search() {
  const [params, setParams] = useSearchParams();
  const [page, setPage] = useState(1);
  const subjects = useLoad(() => get<Subject[]>("/subjects"), []);
  const stages = useLoad(() => get<Stage[]>("/education-stages"), []);
  const cities = useLoad(() => get<City[]>("/cities"), []);

  const filters = {
    subjectId: params.get("subjectId") ?? "", stageId: params.get("stageId") ?? "", cityId: params.get("cityId") ?? "",
    mode: params.get("mode") ?? "", sort: params.get("sort") ?? "",
    q: params.get("q") ?? "", maxPrice: params.get("maxPrice") ?? "", minRating: params.get("minRating") ?? "",
    language: params.get("language") ?? "", availableOnly: params.get("availableOnly") ?? ""
  };
  const key = JSON.stringify([filters, page]);
  const result = useLoad(() => get<Paged<TeacherCard>>(`/teachers${qs({ ...filters, page, pageSize: 12 })}`), [key]);

  const change = (k: string, v: string) => {
    const next = new URLSearchParams(params);
    v ? next.set(k, v) : next.delete(k);
    setParams(next, { replace: true }); setPage(1);
  };
  // عدد المرشحات المخفية داخل «مزيد من المرشحات» لتظهر مفتوحة وبعدّاد عند وجودها
  const extraActive = [filters.cityId, filters.maxPrice, filters.minRating, filters.language, filters.sort, filters.availableOnly].filter(Boolean).length;
  const anyActive = extraActive > 0 || !!(filters.q || filters.subjectId || filters.stageId || filters.mode);
  // «بحث» = طبّق الزائر بحثًا أو مرشحًا فعليًا (لا مجرد فتح القائمة الافتراضية)
  useEffect(() => { if (anyActive) track("search"); }, [anyActive]);
  const totalPages = result.data ? Math.max(1, Math.ceil(result.data.totalCount / result.data.pageSize)) : 1;

  return (
    <>
      <div className="hero">
        <FireTorch className="hero-lamp" />
        <div className="hero-in">
          <h1>مدرس موثّق لكل مادة، في منزلك أو عن بُعد</h1>
          <p>قارن المدرسين حسب المادة والمرحلة والسعر، واحجز الوقت المناسب لك.</p>
        </div>
      </div>
      <section className="page" aria-label="ابحث عن مدرس">
      <div className="filters" role="search">
        <div className="filters-main">
          <input type="search" className="search-in" aria-label="ابحث بالاسم أو المادة" placeholder="ابحث باسم المدرس أو المادة…" maxLength={60}
            value={filters.q} onChange={e => change("q", e.target.value)} />
          <select aria-label="المادة" value={filters.subjectId} onChange={e => change("subjectId", e.target.value)}>
            <option value="">كل المواد</option>{subjects.data?.map(s => <option key={s.id} value={s.id}>{s.nameAr}</option>)}
          </select>
          <select aria-label="المرحلة" value={filters.stageId} onChange={e => change("stageId", e.target.value)}>
            <option value="">كل المراحل</option>{stages.data?.map(s => <option key={s.id} value={s.id}>{s.nameAr}</option>)}
          </select>
          <select aria-label="نمط الحصة" value={filters.mode} onChange={e => change("mode", e.target.value)}>
            <option value="">أي نمط</option><option value="Online">عن بُعد</option><option value="Home">منزلي</option>
          </select>
        </div>
        <details className="more-filters" open={extraActive > 0 || undefined}>
          <summary>مزيد من المرشحات{extraActive > 0 && <span className="count">{extraActive}</span>}</summary>
          <div className="filters-extra">
            <select aria-label="المدينة" value={filters.cityId} onChange={e => change("cityId", e.target.value)}>
              <option value="">كل المدن</option>{cities.data?.map(c => <option key={c.id} value={c.id}>{c.nameAr}</option>)}
            </select>
            <select aria-label="أعلى سعر" value={filters.maxPrice} onChange={e => change("maxPrice", e.target.value)}>
              <option value="">أي سعر</option>{[50, 80, 100, 150, 200].map(p => <option key={p} value={p}>حتى {p} ريال</option>)}
            </select>
            <select aria-label="التقييم" value={filters.minRating} onChange={e => change("minRating", e.target.value)}>
              <option value="">أي تقييم</option><option value="4.5">4.5 فأعلى</option><option value="4">4 فأعلى</option><option value="3">3 فأعلى</option>
            </select>
            <select aria-label="لغة التدريس" value={filters.language} onChange={e => change("language", e.target.value)}>
              <option value="">أي لغة</option>{Object.entries(languageAr).map(([c, n]) => <option key={c} value={c}>{n}</option>)}
            </select>
            <select aria-label="الترتيب" value={filters.sort} onChange={e => change("sort", e.target.value)}>
              <option value="">الترتيب: الأنسب</option><option value="PriceAsc">الأقل سعرًا</option>
              <option value="PriceDesc">الأعلى سعرًا</option><option value="RatingDesc">الأعلى تقييمًا</option>
              <option value="NearestAvailability">الأقرب موعدًا</option>
            </select>
            <label className="check">
              <input type="checkbox" checked={filters.availableOnly === "true"} onChange={e => change("availableOnly", e.target.checked ? "true" : "")} />
              متاح للحجز فقط
            </label>
            {anyActive && <button type="button" className="link" onClick={() => { setParams(new URLSearchParams(), { replace: true }); setPage(1); }}>مسح كل المرشحات</button>}
          </div>
        </details>
      </div>
      {!anyActive && page === 1 && <HomeSuggestions subjects={subjects.data} />}
      <ErrorNote error={result.error} />
      {result.loading && !result.data && <Loading />}
      {result.data && result.data.items.length === 0 && <Empty>لا يوجد مدرسون بهذه الخيارات. جرّب إزالة بعض المرشحات.</Empty>}
      {result.data && result.data.items.length > 0 && <p className="results-head">{result.data.totalCount} مدرس</p>}
      <ul className="cards grid">
        {result.data?.items.map(t => (
          <li key={t.id} className="card teacher-card">
            <FavoriteButton teacherId={t.id} className="card-fav" />
            <div className="head">
              <TeacherAvatar id={t.id} name={t.displayName} has={t.hasAvatar} />
              <div>
                <h2><Link to={`/teachers/${t.id}`}>{t.displayName}</Link>{t.isVerified && <span className="badge">موثّق</span>}</h2>
                <p className="meta">{modeAr[t.modes]}</p>
              </div>
            </div>
            <p className="bio">{t.bioExcerpt}</p>
            <ul className="chips">{t.subjects.map(s => <li key={s.id} className="chip">{s.nameAr}</li>)}</ul>
            {t.nextAvailableUtc && <p className="meta">أقرب موعد: {formatWhen(t.nextAvailableUtc)}</p>}
            <div className="foot-row">
              {t.ratingAverage != null ? <span className="rating">{t.ratingAverage.toFixed(1)} <small className="meta">({t.ratingCount})</small></span> : <span className="meta">بلا تقييمات بعد</span>}
              {t.minPrice != null && <span className="price"><small>من </small>{formatMoney(t.minPrice, t.currency)}</span>}
            </div>
          </li>
        ))}
      </ul>
      {totalPages > 1 && (
        <nav className="pager" aria-label="الصفحات">
          <button disabled={page <= 1} onClick={() => setPage(p => p - 1)}>السابق</button>
          <span>{page} / {totalPages}</span>
          <button disabled={page >= totalPages} onClick={() => setPage(p => p + 1)}>التالي</button>
        </nav>
      )}
      </section>
    </>
  );
}
