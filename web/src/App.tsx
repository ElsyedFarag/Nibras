import { BrowserRouter, Link, NavLink, Navigate, Route, Routes, useLocation } from "react-router-dom";
import { lazy, Suspense, useEffect, useRef, useState, type ComponentType, type ReactNode } from "react";
import { AuthProvider, can, isCustomer, useAuth } from "./auth";
import { returnPath } from "./authui";
import { Login, Register, VerifyOtp } from "./pages/Auth";
import { Search } from "./pages/Search";
import { TeacherPage } from "./pages/Teacher";
import { Bookings } from "./pages/Bookings";
import { Notifications } from "./pages/Notifications";
import { Favorites } from "./pages/Favorites";
import { Addresses } from "./pages/Addresses";
import { Account } from "./pages/Account";
import { ProfilePage } from "./pages/Profile";
import { useMyAvatarLoader } from "./avatar";
import { InstallPrompt } from "./install";
import { track } from "./analytics";
import { FeedbackProvider, useFeedback } from "./feedback";
import { DdLink, NAV_CLOSE, NAV_OPEN, StaffMenu, UserMenu } from "./nav";
import { get } from "./api";
import { startLive } from "./live";
import { UnreadMessagesProvider } from "./pages/Chat";
import { LIVE_EVENT, type LiveDetail } from "./liveEvents";
import type { NoticeList } from "./types";
import { ForgotPassword, ResetPassword } from "./pages/Recover";
import { Policies, PrivacyPolicy, Terms } from "./pages/Legal";
import { adminLinks } from "./adminNav";
import { TwoFactorPrompt } from "./twofactor";
import { About, Contact, Faq } from "./pages/Info";
import { ConnectionBanner, ErrorBoundary, NotFound } from "./boundary";
import { AnnouncementBanner } from "./announcements";
import { Loading } from "./ui";

// الصفحات الثقيلة والخاصة بالأدوار تُحمَّل عند الحاجة فقط: أخف على الجوال وأسرع في الفتح الأول
const lazyPage = <K extends string>(load: () => Promise<Record<K, ComponentType>>, name: K) =>
  lazy(() => load().then(m => ({ default: m[name] })));
const Landing = lazyPage(() => import("./pages/Landing"), "Landing");
const GuardianDashboard = lazyPage(() => import("./pages/GuardianDashboard"), "GuardianDashboard");
const TeacherArea = lazyPage(() => import("./pages/TeacherArea"), "TeacherArea");
const AdminShell = lazyPage(() => import("./pages/AdminShell"), "AdminShell");
const AdminTeachers = lazyPage(() => import("./pages/AdminTeachers"), "AdminTeachers");
const AdminAnnouncements = lazyPage(() => import("./pages/AdminAnnouncements"), "AdminAnnouncements");
const AdminCatalog = lazyPage(() => import("./pages/AdminCatalog"), "AdminCatalog");
const AdminSupport = lazyPage(() => import("./pages/AdminSupport"), "AdminSupport");
const AdminFinance = lazyPage(() => import("./pages/AdminFinance"), "AdminFinance");
const AdminDashboard = lazyPage(() => import("./pages/AdminDashboard"), "AdminDashboard");
const AdminUsers = lazyPage(() => import("./pages/AdminUsers"), "AdminUsers");
const AdminRoles = lazyPage(() => import("./pages/AdminRoles"), "AdminRoles");
const Support = lazyPage(() => import("./pages/Support"), "Support");
const ReceiptPage = lazyPage(() => import("./pages/Receipt"), "ReceiptPage");
const TwoFactorSetup = lazyPage(() => import("./pages/TwoFactorSetup"), "TwoFactorSetup");

function Protected({ children, customerOnly = false, parentOnly = false, teacherOnly = false, reviewerOnly = false, adminOnly = false, supportOnly = false, financeOnly = false, perm, permRoles = ["Admin"] }: { children: ReactNode; customerOnly?: boolean; parentOnly?: boolean; teacherOnly?: boolean; reviewerOnly?: boolean; adminOnly?: boolean; supportOnly?: boolean; financeOnly?: boolean; perm?: string; permRoles?: string[] }) {
  const { user, ready } = useAuth();
  const loc = useLocation();
  if (!ready) return <p className="hint pad">جارٍ التحميل…</p>;
  if (!user) return <Navigate to="/login" replace state={{ from: returnPath(loc) }} />;
  if (customerOnly && !isCustomer(user)) return <p className="empty pad">هذه الصفحة لحسابات الطلاب وأولياء الأمور.</p>;
  if (parentOnly && !user.roles.includes("Parent")) return <p className="empty pad">هذه الصفحة لحسابات أولياء الأمور.</p>;
  if (teacherOnly && !user.roles.includes("Teacher")) return <p className="empty pad">هذه الصفحة لحسابات المدرسين.</p>;
  if (reviewerOnly && !can(user, "teachers.review", "Admin", "TeacherReviewer")) return <p className="empty pad">هذه الصفحة للمراجعين والإدارة.</p>;
  if (adminOnly && !user.roles.includes("Admin")) return <p className="empty pad">هذه الصفحة للإدارة.</p>;
  if (supportOnly && !can(user, "support.manage", "Support")) return <p className="empty pad">هذه الصفحة لموظفي الدعم.</p>;
  if (perm && !can(user, perm, ...permRoles)) return <p className="empty pad">لا تملك صلاحية هذه الصفحة.</p>;
  if (financeOnly && !can(user, "finance.manage", "Admin", "Finance")) return <p className="empty pad">هذه الصفحة للمالية والإدارة.</p>;
  return <>{children}</>;
}

/** شعار المصباح: لهب عنبري داخل زجاج المصباح، يرمز لاسم «نبراس». */
function Lamp() {
  return (
    <svg viewBox="0 0 32 32" aria-hidden="true" focusable="false">
      <path d="M16 2c2.6 3.2 5.4 5.7 5.4 9.6a5.4 5.4 0 0 1-10.8 0C10.6 7.7 13.4 5.2 16 2Z" fill="#f0b23a" />
      <path d="M10 18h12l-1.4 8.2a2 2 0 0 1-2 1.6h-5.2a2 2 0 0 1-2-1.6L10 18Z" fill="none" stroke="#fff" strokeWidth="1.8" strokeLinejoin="round" />
      <path d="M12.5 30h7" stroke="#fff" strokeWidth="1.8" strokeLinecap="round" />
    </svg>
  );
}

/** يراقب الإشعارات: شارة بعدد غير المقروء، وعند وصول جديد ينبّه ويصدر صوتًا. أول تحميل صامت. */
function useNotificationWatcher(loggedIn: boolean) {
  const fb = useFeedback();
  const [unread, setUnread] = useState(0);
  const last = useRef<number | null>(null);
  const fbRef = useRef(fb);
  fbRef.current = fb;

  useEffect(() => {
    if (!loggedIn) { last.current = null; setUnread(0); return; }
    let live = true;
    const check = async (announce: boolean) => {
      try {
        const r = await get<NoticeList>("/me/notifications?pageSize=1");
        if (!live) return;
        const prev = last.current;
        last.current = r.unreadCount;
        setUnread(r.unreadCount);
        if (announce && prev !== null && r.unreadCount > prev) {
          const n = r.items[0];
          fbRef.current.info(n?.title ?? "وصلك إشعار جديد.", { title: "إشعار جديد", silent: true });
          fbRef.current.ding();
        }
      } catch { /* لا نزعج المستخدم بفشل المراقبة */ }
    };
    void check(false);
    const timer = window.setInterval(() => { if (document.visibilityState === "visible") void check(true); }, 40000);
    const onVisible = () => { if (document.visibilityState === "visible") void check(true); };
    const onChanged = () => void check(false);
    // تنبيه فوري من الخادم: عدّاد الإشعارات يتحدث ويُنبَّه المستخدم حالًا دون انتظار الاستطلاع
    const onLive = (e: Event) => {
      const t = (e as CustomEvent<LiveDetail>).detail?.type;
      if (t === "notification" || t === "resync") void check(true);
    };
    window.addEventListener(LIVE_EVENT, onLive);
    document.addEventListener("visibilitychange", onVisible);
    window.addEventListener("nibras:notifications-changed", onChanged);
    return () => {
      live = false; window.clearInterval(timer);
      document.removeEventListener("visibilitychange", onVisible);
      window.removeEventListener("nibras:notifications-changed", onChanged);
      window.removeEventListener(LIVE_EVENT, onLive);
    };
  }, [loggedIn]);

  return unread;
}

function Shell({ children }: { children: ReactNode }) {
  const { user, logout } = useAuth();
  const unread = useNotificationWatcher(!!user);
  useEffect(() => { track("visit"); }, []); // زيارة مجهولة: مرة لكل جلسة، وليس من صفحات الإدارة
  // قناة التحديث الفوري مفتوحة ما دام المستخدم مسجّلًا (لا تُفتح في الاختبارات)
  const userId = user?.id;
  useEffect(() => {
    const mode = (import.meta as unknown as { env?: { MODE?: string } }).env?.MODE;
    if (!userId || mode === "test") return;
    return startLive();
  }, [userId]);
  useMyAvatarLoader();
  const [open, setOpen] = useState(false);
  const loc = useLocation();
  const { pathname } = loc;
  // عند التنقل: ابدأ من أعلى الصفحة وأغلق قائمة الجوال (وإلا بقي المستخدم في منتصف الصفحة الجديدة)
  useEffect(() => { window.scrollTo?.(0, 0); setOpen(false); }, [pathname]);
  // قائمة الجوال: تُغلق بالنقر خارجها وبـ Escape، وبفتح قائمة المستخدم (لا تتراكبان)
  const navRef = useRef<HTMLElement>(null);
  useEffect(() => {
    const close = () => setOpen(false);
    window.addEventListener(NAV_CLOSE, close);
    return () => window.removeEventListener(NAV_CLOSE, close);
  }, []);
  useEffect(() => {
    if (!open) return;
    const onDown = (e: MouseEvent) => {
      const t = e.target as Node;
      if (navRef.current?.contains(t) || (t as HTMLElement).closest?.(".menu-btn")) return;
      setOpen(false);
    };
    const onKey = (e: KeyboardEvent) => { if (e.key === "Escape") setOpen(false); };
    document.addEventListener("mousedown", onDown);
    document.addEventListener("keydown", onKey);
    return () => { document.removeEventListener("mousedown", onDown); document.removeEventListener("keydown", onKey); };
  }, [open]);
  const staffLinks: [string, string][] = adminLinks(user).map(l => [l.to, l.label]);
  return (
    <>
      <a className="skip" href="#main">انتقل إلى المحتوى</a>
      <AnnouncementBanner />
      <header className="top">
        <div className="top-in">
        <Link to="/" className="brand"><Lamp />نبراس</Link>
        <button type="button" className="menu-btn" aria-expanded={open} aria-controls="main-nav" aria-label={open ? "إغلاق" : "القائمة"}
          onClick={() => { if (!open) window.dispatchEvent(new Event(NAV_OPEN)); setOpen(o => !o); }}>
          <span className="burger" aria-hidden="true" />
        </button>
        <nav id="main-nav" ref={navRef} className={open ? "open" : ""} aria-label="التنقل الرئيسي" onClick={e => { if ((e.target as HTMLElement).closest("a")) setOpen(false); }}>
          <NavLink to="/">المدرسون</NavLink>
          {user?.roles.includes("Teacher") && <NavLink to="/teacher">لوحة المدرس</NavLink>}
          {user && isCustomer(user) && <>
            {user.roles.includes("Parent") && <NavLink to="/parent">لوحة ولي الأمر</NavLink>}
            <NavLink to="/bookings">حجوزاتي</NavLink>
            <NavLink to="/favorites">المفضلة</NavLink>
          </>}
          {user && <NavLink to="/notifications">الإشعارات{unread > 0 && <span className="nav-badge" aria-label={`${unread} غير مقروء`}>{unread > 99 ? "99+" : unread}</span>}</NavLink>}
          {staffLinks.length > 0 && <StaffMenu>{staffLinks.map(([to, text]) => <DdLink key={to} to={to}>{text}</DdLink>)}</StaffMenu>}
        </nav>
        <div className="who">
          {user ? <UserMenu user={user} customer={isCustomer(user)} onLogout={() => logout()} /> : <><Link to="/register" className="join">حساب جديد</Link><Link to="/login" state={{ from: returnPath(loc) }} className="enter">دخول</Link></>}
        </div>
        </div>
      </header>
      <ConnectionBanner />
      <TwoFactorPrompt />
      <main id="main" tabIndex={-1}>
        <ErrorBoundary resetKey={pathname}>
          <Suspense fallback={<Loading />}>
            {user ? <UnreadMessagesProvider>{children}</UnreadMessagesProvider> : children}
          </Suspense>
        </ErrorBoundary>
      </main>
      <footer className="foot">
        <nav className="foot-links" aria-label="روابط المنصة">
          <Link to="/about">عن نبراس</Link>
          <Link to="/help">مركز المساعدة</Link>
          <Link to="/contact">تواصل معنا</Link>
          <Link to="/terms">شروط الاستخدام</Link>
          <Link to="/privacy">سياسة الخصوصية</Link>
          <Link to="/policies">الإلغاء والاسترداد</Link>
        </nav>
        <InstallPrompt />
        <p>نبراس: منصة الدروس الخصوصية في السعودية</p>
      </footer>
    </>
  );
}

export function App() {
  return (
    <BrowserRouter>
      <FeedbackProvider>
      <AuthProvider>
        <Shell>
          <Routes>
            <Route path="/" element={<Search />} />
            <Route path="/teachers/:id" element={<TeacherPage />} />
            <Route path="/login" element={<Login />} />
            <Route path="/register" element={<Register />} />
            <Route path="/verify" element={<VerifyOtp />} />
            <Route path="/two-factor-setup" element={<TwoFactorSetup />} />
            <Route path="/forgot-password" element={<ForgotPassword />} />
            <Route path="/reset-password" element={<ResetPassword />} />
            <Route path="/profile" element={<Protected><ProfilePage /></Protected>} />
            <Route path="/account" element={<Protected><Account /></Protected>} />
            <Route path="/bookings/:id/receipt" element={<Protected customerOnly><ReceiptPage /></Protected>} />
            <Route path="/bookings" element={<Protected customerOnly><Bookings /></Protected>} />
            <Route path="/parent" element={<Protected parentOnly><GuardianDashboard /></Protected>} />
            <Route path="/favorites" element={<Protected customerOnly><Favorites /></Protected>} />
            <Route path="/addresses" element={<Protected customerOnly><Addresses /></Protected>} />
            <Route path="/teacher" element={<Protected teacherOnly><TeacherArea /></Protected>} />
            <Route element={<AdminShell />}>
            <Route path="/admin/teachers" element={<Protected reviewerOnly><AdminTeachers /></Protected>} />
            <Route path="/admin/announcements" element={<Protected perm="catalog.manage"><AdminAnnouncements /></Protected>} />
            <Route path="/admin/districts" element={<Protected perm="catalog.manage"><AdminCatalog /></Protected>} />
            <Route path="/admin/users" element={<Protected perm="accounts.support" permRoles={["Admin", "Support"]}><AdminUsers /></Protected>} />
            <Route path="/admin/roles" element={<Protected adminOnly><AdminRoles /></Protected>} />
            <Route path="/admin/dashboard" element={<Protected perm="dashboard.view"><AdminDashboard /></Protected>} />
            <Route path="/admin/finance" element={<Protected financeOnly><AdminFinance /></Protected>} />
            <Route path="/admin/support" element={<Protected><AdminSupport /></Protected>} />
            </Route>
            <Route path="/notifications" element={<Protected><Notifications /></Protected>} />
            <Route path="/support" element={<Protected><Support /></Protected>} />
            <Route path="/about" element={<About />} />
            <Route path="/faq" element={<Faq />} />
            <Route path="/tutors/:subjectId" element={<Landing />} />
            <Route path="/tutors/:subjectId/:cityId" element={<Landing />} />
            <Route path="/help" element={<Faq />} />
            <Route path="/contact" element={<Contact />} />
            <Route path="/terms" element={<Terms />} />
            <Route path="/privacy" element={<PrivacyPolicy />} />
            <Route path="/policies" element={<Policies />} />
            <Route path="*" element={<NotFound />} />
          </Routes>
        </Shell>
      </AuthProvider>
      </FeedbackProvider>
    </BrowserRouter>
  );
}
