import { useState } from "react";
import { get, qs } from "../api";
import { bookingStatusAr, formatMoney } from "../labels";
import type { Analytics, Funnel } from "../types";
import { ErrorNote, useLoad, Busy } from "../ui";

const periods = [{ days: 7, label: "آخر 7 أيام" }, { days: 30, label: "آخر 30 يومًا" }, { days: 90, label: "آخر 90 يومًا" }];

function Stat({ label, value, money }: { label: string; value: string; money?: boolean }) {
  return <li className={money ? "card money" : "card"}><strong>{value}</strong><p className="meta">{label}</p></li>;
}

/** تحليلات الفترة للإدارة: أرقام تجميعية وعمودان لكل يوم (حجوزات ومكتملة) وأعلى الأحياء طلبًا. */
export function AdminAnalytics() {
  const [days, setDays] = useState(30);
  const a = useLoad(() => {
    const to = new Date(); const from = new Date(Date.now() - (days - 1) * 86_400_000);
    const iso = (d: Date) => d.toLocaleDateString("en-CA", { timeZone: "Asia/Riyadh" });
    return get<Analytics>(`/admin/dashboard/analytics${qs({ from: iso(from), to: iso(to) })}`);
  }, [days]);
  const f = useLoad(() => {
    const to = new Date(); const from = new Date(Date.now() - (days - 1) * 86_400_000);
    const iso = (d: Date) => d.toLocaleDateString("en-CA", { timeZone: "Asia/Riyadh" });
    return get<Funnel>(`/admin/dashboard/funnel${qs({ from: iso(from), to: iso(to) })}`);
  }, [days]);
  const x = a.data;
  const max = x ? Math.max(1, ...x.daily.map(d => d.bookings)) : 1;

  return (
    <section>
      <h2>التحليلات</h2>
      <div className="tabs" role="tablist" aria-label="الفترة">
        {periods.map(p => (
          <button key={p.days} role="tab" aria-selected={days === p.days} className={days === p.days ? "on" : ""} onClick={() => setDays(p.days)}>{p.label}</button>
        ))}
      </div>
      <ErrorNote error={a.error} /><Busy load={a} />
      {x && (
        <>
          <ul className="cards grid kpis-4">
            <Stat label="إجمالي الحجوزات" value={String(x.totalBookings)} />
            <Stat label="حصص مكتملة" value={String(x.completed)} />
            <Stat label="حصص ملغاة" value={String(x.cancelled)} />
            <Stat label="نسبة الإلغاء" value={`${(x.cancellationRate * 100).toFixed(1)}%`} />
            <Stat label="مدرسون نشطون" value={String(x.activeTeachers)} />
            <Stat money label="إجمالي المدفوعات المعترف بها" value={formatMoney(x.grossAmount)} />
            <Stat money label="عمولة المنصة" value={formatMoney(x.commissionAmount)} />
            <Stat money label="متوسط قيمة الحجز" value={formatMoney(x.averageBookingValue)} />
          </ul>

          <h3>الحجوزات يوميًا</h3>
          <div className="bars" role="img" aria-label={`الحجوزات اليومية من ${x.from} إلى ${x.to}`}>
            {x.daily.map(d => (
              <span key={d.date} className="bar" title={`${d.date}: ${d.bookings} حجز، ${d.completed} مكتملة`}
                style={{ height: `${Math.max(d.bookings > 0 ? 6 : 2, (d.bookings / max) * 100)}%` }} />
            ))}
          </div>
          <div className="bars-axis" aria-hidden="true"><span>{x.from}</span><span>{x.to}</span></div>

          <div className="two-col">
            <div>
              <h3>حسب الحالة</h3>
              <ul className="plain">
                {x.byStatus.map(s => <li key={s.status}>{bookingStatusAr[s.status as keyof typeof bookingStatusAr] ?? s.status}: <strong>{s.count}</strong></li>)}
                {x.byStatus.length === 0 && <li className="meta">لا حجوزات في هذه الفترة.</li>}
              </ul>
            </div>
            <div>
              <h3>أعلى الأحياء طلبًا (الحصص المنزلية)</h3>
              <ul className="plain">
                {x.topDistricts.map(d => <li key={d.districtId}>{d.districtNameAr}: <strong>{d.bookings}</strong> <small className="meta">({d.completed} مكتملة)</small></li>)}
                {x.topDistricts.length === 0 && <li className="meta">لا حصص منزلية في هذه الفترة.</li>}
              </ul>
            </div>
          </div>
        </>
      )}

      <h3>مسار الاستخدام</h3>
      <ErrorNote error={f.error} />
      {f.data && (
        <>
          <ol className="plain funnel" aria-label="مسار الاستخدام من الزيارة إلى الحجز المؤكد">
            {f.data.steps.map(st => {
              const top = Math.max(1, f.data!.steps[0].count);
              return (
                <li key={st.key}>
                  {st.label}: <strong>{st.count}</strong>
                  {st.rateFromPrevious != null && <small className="meta"> ({(st.rateFromPrevious * 100).toFixed(1)}% من الخطوة السابقة)</small>}
                  <progress max={top} value={Math.min(st.count, top)} aria-hidden="true" />
                </li>
              );
            })}
          </ol>
          {f.data.overallRate != null && <p>التحويل الكلي: <strong>{(f.data.overallRate * 100).toFixed(1)}%</strong></p>}
          <p className="meta">العدّادات مجهولة بالكامل (جلسة واحدة لكل حدث، بلا هوية أو عنوان شبكة) وتحترم إعداد «عدم التتبع».</p>
        </>
      )}
    </section>
  );
}
