import { Link } from "react-router-dom";
import { TeacherAvatar } from "../avatar";
import { get, qs } from "../api";
import { formatMoney, formatWhen } from "../labels";
import type { Paged, Subject, TeacherCard } from "../types";
import { useLoad } from "../ui";

function MiniTeacher({ t, note }: { t: TeacherCard; note: string }) {
  return (
    <li className="mini-teacher">
      <TeacherAvatar id={t.id} name={t.displayName} has={t.hasAvatar} />
      <div>
        <Link to={`/teachers/${t.id}`}>{t.displayName}</Link>
        <p className="meta">{note}</p>
      </div>
      {t.minPrice != null && <span className="price"><small>من </small>{formatMoney(t.minPrice, t.currency)}</span>}
    </li>
  );
}

function Row({ title, sort, note }: { title: string; sort: string; note: (t: TeacherCard) => string }) {
  const r = useLoad(() => get<Paged<TeacherCard>>(`/teachers${qs({ sort, pageSize: 4 })}`), [sort]);
  const items = r.data?.items ?? [];
  if (items.length === 0) return null;
  return (
    <div className="suggest-col">
      <h2>{title}</h2>
      <ul className="mini-list">{items.map(t => <MiniTeacher key={t.id} t={t} note={note(t)} />)}</ul>
    </div>
  );
}

const steps = [
  { n: 1, t: "ابحث وقارن", d: "اختر المادة والمرحلة وقارن المدرسين الموثّقين حسب السعر والتقييم." },
  { n: 2, t: "احجز الوقت", d: "أرسل طلب الحجز في موعد يناسبك، ويصلك الرد من المدرس." },
  { n: 3, t: "تعلّم بثقة", d: "ادفع بعد الموافقة، واحضر الحصة في منزلك أو عن بُعد، ثم قيّم تجربتك." }
];

/** اقتراحات الصفحة الرئيسية: مواد شائعة، مدرسون مقترحون، وخطوات الاستخدام. تظهر فقط قبل تطبيق أي مرشح. */
export function HomeSuggestions({ subjects }: { subjects: Subject[] | null | undefined }) {
  return (
    <div className="suggestions">
      {subjects && subjects.length > 0 && (
        <section aria-label="ابدأ من المادة">
          <h2>ابدأ من المادة</h2>
          <ul className="subject-chips">
            {subjects.slice(0, 10).map(s => <li key={s.id}><Link to={`/?subjectId=${s.id}`}>{s.nameAr}</Link></li>)}
          </ul>
        </section>
      )}
      <section className="suggest-cols" aria-label="مدرسون مقترحون">
        <Row title="الأعلى تقييمًا" sort="RatingDesc" note={t => t.ratingAverage != null ? `★ ${t.ratingAverage.toFixed(1)} (${t.ratingCount} تقييم)` : "جديد على المنصة"} />
        <Row title="الأقرب موعدًا" sort="NearestAvailability" note={t => t.nextAvailableUtc ? formatWhen(t.nextAvailableUtc) : "تواصل للحجز"} />
      </section>
      <section aria-label="كيف تعمل نبراس">
        <h2>كيف تعمل نبراس؟</h2>
        <ol className="how-steps">
          {steps.map(s => <li key={s.n}><span className="step-n" aria-hidden="true">{s.n}</span><strong>{s.t}</strong><p>{s.d}</p></li>)}
        </ol>
      </section>
    </div>
  );
}
