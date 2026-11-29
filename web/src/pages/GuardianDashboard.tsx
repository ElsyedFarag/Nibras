import { useState } from "react";
import { Link } from "react-router-dom";
import { formatWhen } from "../labels";
import { get } from "../api";
import type { GuardianChild, GuardianDashboard as Dash, GuardianLesson } from "../types";
import { Busy, Empty, ErrorNote, Page, useLoad } from "../ui";
import { useSeo } from "../seo";

const modeAr: Record<string, string> = { Online: "أونلاين", Home: "منزلية" };

function age(dob: string | null): number | null {
  if (!dob) return null;
  const d = new Date(dob), n = new Date();
  let a = n.getFullYear() - d.getFullYear();
  if (n < new Date(n.getFullYear(), d.getMonth(), d.getDate())) a--;
  return a >= 0 ? a : null;
}

function Lesson({ l, report }: { l: GuardianLesson; report?: boolean }) {
  return (
    <li className="gd-lesson">
      <div className="gd-lesson-head">
        <strong>{l.subjectName}</strong>
        <span className="pill">{modeAr[l.mode] ?? l.mode}</span>
      </div>
      <p className="hint">{formatWhen(l.startUtc)} · {l.teacherName}</p>
      {report && (l.summary
        ? <div className="gd-report">
            <p><strong>ملخص المدرس:</strong> {l.summary}</p>
            {l.homework && <p className="gd-hw"><strong>الواجب:</strong> {l.homework}</p>}
          </div>
        : <p className="hint">لم يكتب المدرس ملخصًا لهذه الحصة بعد.</p>)}
      <Link className="gd-link" to="/bookings">كل الحجوزات</Link>
    </li>
  );
}

function Child({ c }: { c: GuardianChild }) {
  const [tab, setTab] = useState<"upcoming" | "recent">(c.upcoming.length ? "upcoming" : "recent");
  const a = age(c.dateOfBirth);
  return (
    <section className="card gd-child" aria-label={c.fullName}>
      <header className="gd-head">
        <div className="gd-avatar" aria-hidden="true">{c.fullName.trim().charAt(0)}</div>
        <div>
          <h2>{c.fullName}</h2>
          {a !== null && <p className="hint">{a} سنة</p>}
        </div>
      </header>
      <dl className="gd-stats">
        <div><dt>حصص مكتملة</dt><dd>{c.completedLessons}</dd></div>
        <div><dt>ساعات التعلّم</dt><dd>{c.completedHours}</dd></div>
        <div><dt>حصص قادمة</dt><dd>{c.upcomingCount}</dd></div>
        <div><dt>واجبات</dt><dd>{c.pendingHomework}</dd></div>
      </dl>
      {c.teachers.length > 0 && <p className="hint">المدرسون: {c.teachers.join("، ")}</p>}
      <div className="tabs" role="tablist" aria-label={`حصص ${c.fullName}`}>
        <button type="button" role="tab" aria-selected={tab === "upcoming"} onClick={() => setTab("upcoming")}>القادمة ({c.upcomingCount})</button>
        <button type="button" role="tab" aria-selected={tab === "recent"} onClick={() => setTab("recent")}>التقارير الأخيرة</button>
      </div>
      <ul className="gd-list">
        {tab === "upcoming"
          ? (c.upcoming.length ? c.upcoming.map(l => <Lesson key={l.bookingId} l={l} />) : <li><Empty>لا توجد حصص قادمة.</Empty></li>)
          : (c.recent.length ? c.recent.map(l => <Lesson key={l.bookingId} l={l} report />) : <li><Empty>لا توجد حصص مكتملة بعد.</Empty></li>)}
      </ul>
      <p><Link to="/">احجز حصة لـ {c.fullName.split(" ")[0]}</Link></p>
    </section>
  );
}

export function GuardianDashboard() {
  useSeo({ title: "لوحة ولي الأمر", noindex: true });
  const d = useLoad(() => get<Dash>("/me/guardian/dashboard"), []);
  return (
    <Page title="لوحة ولي الأمر" lead="تابع أبناءك وحصصهم وتقارير المدرسين في مكان واحد.">
      <ErrorNote error={d.error} /><Busy load={d} />
      {d.data && d.data.children.length === 0 && (
        <Empty>لم تضف أبناءً بعد. <Link to="/account">أضف ابنك أو ابنتك من حسابك</Link> لتتابع حصصهم هنا.</Empty>
      )}
      {d.data && d.data.children.length > 0 && <>
        <p className="gd-total" role="status">{d.data.children.length} من الأبناء · {d.data.totalUpcoming} حصة قادمة · {d.data.totalCompleted} حصة مكتملة</p>
        <div className="gd-grid">{d.data.children.map(c => <Child key={c.id} c={c} />)}</div>
      </>}
    </Page>
  );
}
