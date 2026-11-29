import { Link } from "react-router-dom";
import { useAuth } from "../auth";
import { Page } from "../ui";

/** صفحات التعريف بالمنصة. لا أرقام ولا آراء مختلقة: كل ما هنا يصف سلوك النظام الحالي. */

const CONTACT_EMAIL = ((import.meta as unknown as { env?: Record<string, string | undefined> }).env?.VITE_CONTACT_EMAIL ?? "").trim();

export function About() {
  const { user } = useAuth();
  return (
    <Page title="عن نبراس" lead="منصة تربط الطلاب وأولياء الأمور بمدرسين خصوصيين موثّقين، أونلاين أو في المنزل." className="info">
      <section>
        <h2>لماذا نبراس؟</h2>
        <p>العثور على مدرس مناسب يعني عادةً رسائل متفرقة، وأسعارًا غير واضحة، وتحويلات بلا ضمان. نبراس يجمع ذلك في مكان واحد: بحث ومقارنة، وحجز بموعد واضح، ودفع محمي، ودعم عند الحاجة.</p>
      </section>
      <section>
        <h2>ما الذي نقدمه</h2>
        <ul className="info-grid">
          <li><strong>مدرسون موثّقون</strong><p>تُراجع هوية المدرس ومؤهلاته قبل ظهوره في البحث.</p></li>
          <li><strong>حصص منزلية أو عن بُعد</strong><p>اختر ما يناسبك؛ والحصص الأونلاين تُعقد داخل غرفة اجتماع مؤمَّنة تفتح قبل الموعد.</p></li>
          <li><strong>دفع محمي</strong><p>يُحتجز المبلغ ولا يُصرف للمدرس إلا بعد اكتمال الحصة.</p></li>
          <li><strong>سياسات واضحة</strong><p>إلغاء واسترداد وإعادة جدولة ونزاعات بقواعد معلنة وقرارات مكتوبة.</p></li>
        </ul>
      </section>
      <section>
        <h2>كيف تجد مدرسًا قريبًا منك</h2>
        <p>اختر <strong>المدينة والحي</strong> عند البحث لترى المدرسين الذين يخدمون منطقتك للحصص المنزلية، أو ابحث عن مدرس أونلاين من أي مكان.</p>
      </section>
      <section className="info-cta">
        <h2>ابدأ الآن</h2>
        <div className="actions">
          <Link className="button-link primary" to="/">ابحث عن مدرس</Link>
          {!user && <Link className="button-link" to="/register">أنشئ حسابًا</Link>}
          <Link className="button-link" to="/help">مركز المساعدة</Link>
        </div>
      </section>
    </Page>
  );
}

export { Help as Faq } from "./Help";

export function Contact() {
  const { user } = useAuth();
  return (
    <Page title="تواصل معنا" lead="نرد عادةً خلال يوم عمل." className="info">
      <section>
        <h2>الدعم داخل حسابك</h2>
        <p>أسرع طريقة وأدقها: افتح تذكرة من صفحة الدعم، فتربط بها حجزك مباشرةً وتتابع الرد من حسابك.</p>
        <div className="actions">
          {user
            ? <Link className="button-link primary" to="/support">فتح تذكرة دعم</Link>
            : <><Link className="button-link primary" to="/login">سجّل الدخول للدعم</Link><Link className="button-link" to="/register">أنشئ حسابًا</Link></>}
        </div>
      </section>
      {CONTACT_EMAIL && (
        <section>
          <h2>البريد الإلكتروني</h2>
          <p>للاستفسارات العامة والشراكات: <a href={`mailto:${CONTACT_EMAIL}`} dir="ltr">{CONTACT_EMAIL}</a></p>
        </section>
      )}
      <section>
        <h2>قبل أن تراسلنا</h2>
        <p>قد تجد جوابك سريعًا في <Link to="/help">مركز المساعدة</Link> أو <Link to="/policies">سياسة الإلغاء والاسترداد</Link>.</p>
      </section>
    </Page>
  );
}
