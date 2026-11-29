import { Component, useEffect, useState, type ErrorInfo, type ReactNode } from "react";
import { useSeo } from "./seo";
import { Link } from "react-router-dom";

/**
 * حدّ الأخطاء: انهيار أي صفحة أثناء العرض يعرض رسالة عربية واضحة مع إعادة التحميل أو العودة للرئيسية،
 * بدل شاشة بيضاء. لا يُرسل تفاصيل الخطأ لأي جهة؛ تبقى في وحدة تحكم المتصفح فقط. `resetKey` (مسار الصفحة) يُعيد المحاولة عند التنقل.
 */
export class ErrorBoundary extends Component<{ children: ReactNode; resetKey?: string }, { failed: boolean }> {
  state = { failed: false };

  static getDerivedStateFromError() { return { failed: true }; }

  componentDidCatch(error: Error, info: ErrorInfo) {
    console.error("UI crash:", error, info.componentStack);
  }

  componentDidUpdate(prev: { resetKey?: string }) {
    if (this.state.failed && prev.resetKey !== this.props.resetKey) this.setState({ failed: false });
  }

  render() {
    if (!this.state.failed) return this.props.children;
    return (
      <section className="page narrow fallback" role="alert">
        <h1>حدث خطأ غير متوقع</h1>
        <p className="lead">تعذّر عرض هذه الصفحة. بياناتك محفوظة ولم يضِع شيء. جرّب إعادة التحميل، وإن تكرر الأمر فتواصل مع الدعم.</p>
        <div className="actions">
          <button type="button" className="primary" onClick={() => window.location.reload()}>إعادة تحميل الصفحة</button>
          <Link className="button-link" to="/">العودة للرئيسية</Link>
        </div>
      </section>
    );
  }
}

/** صفحة غير موجودة: رسالة واضحة ومخرج للرئيسية. */
export function NotFound() {
  useSeo({ title: "الصفحة غير موجودة — نبراس", noindex: true });
  return (
    <section className="page narrow fallback">
      <p className="fallback-code" aria-hidden="true">404</p>
      <h1>الصفحة غير موجودة</h1>
      <p className="lead">ربما تغيّر الرابط أو حُذفت الصفحة. يمكنك العودة والبحث عن مدرس.</p>
      <div className="actions"><Link className="button-link primary" to="/">العودة للرئيسية</Link></div>
    </section>
  );
}

/** شريط يظهر عند انقطاع الإنترنت ويختفي عند عودته (التحديث الفوري يستأنف تلقائيًا). */
export function ConnectionBanner() {
  const [online, setOnline] = useState(() => typeof navigator === "undefined" || navigator.onLine !== false);
  useEffect(() => {
    const up = () => setOnline(true);
    const down = () => setOnline(false);
    window.addEventListener("online", up);
    window.addEventListener("offline", down);
    return () => { window.removeEventListener("online", up); window.removeEventListener("offline", down); };
  }, []);
  if (online) return null;
  return <div className="offline-banner" role="status">لا يوجد اتصال بالإنترنت. ستعود الصفحة للتحديث تلقائيًا عند عودة الاتصال.</div>;
}
