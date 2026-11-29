import { useEffect, useRef, useState, type ReactNode } from "react";
import { Link, NavLink, useLocation } from "react-router-dom";
import { AvatarOf } from "./avatar";
import { useFeedback } from "./feedback";
import { roleAr } from "./labels";
import type { UserSummary } from "./types";

/** تنسيق بين قائمة التنقل (الجوال) وقائمة المستخدم: فتح إحداهما يغلق الأخرى بدل تراكبهما. */
export const NAV_OPEN = "nibras:nav-open";
export const NAV_CLOSE = "nibras:nav-close";

/** قائمة منسدلة بسيطة (إفصاح): زر + لوحة. تُغلق بالنقر خارجها وبـ Escape وعند التنقل. */
export function Dropdown({ label, className = "", active = false, onOpen, children }: { label: ReactNode; className?: string; active?: boolean; onOpen?: () => void; children: ReactNode }) {
  const [open, setOpen] = useState(false);
  const ref = useRef<HTMLDivElement>(null);
  const { pathname } = useLocation();
  useEffect(() => setOpen(false), [pathname]);
  useEffect(() => {
    const close = () => setOpen(false);
    window.addEventListener(NAV_OPEN, close);
    return () => window.removeEventListener(NAV_OPEN, close);
  }, []);
  useEffect(() => {
    if (!open) return;
    const onDown = (e: MouseEvent) => { if (!ref.current?.contains(e.target as Node)) setOpen(false); };
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== "Escape") return;
      setOpen(false);
      ref.current?.querySelector<HTMLElement>("button.dd-btn")?.focus();
    };
    document.addEventListener("mousedown", onDown);
    document.addEventListener("keydown", onKey);
    return () => { document.removeEventListener("mousedown", onDown); document.removeEventListener("keydown", onKey); };
  }, [open]);
  return (
    <div className={`dd ${className} ${open ? "open" : ""}`} ref={ref}>
      <button type="button" className={`dd-btn${active ? " active" : ""}`} aria-expanded={open} onClick={() => { if (!open) onOpen?.(); setOpen(o => !o); }}>
        {label}<span className="dd-caret" aria-hidden="true" />
      </button>
      {open && <div className="dd-panel">{children}</div>}
    </div>
  );
}

export const DdLink = ({ to, children }: { to: string; children: ReactNode }) => <NavLink to={to} className="dd-item">{children}</NavLink>;

/** مفتاح تشغيل/كتم أصوات التنبيهات داخل قائمة المستخدم (بدل أيقونة السماعة في الشريط). */
function SoundSwitch() {
  const { soundOn, setSoundOn } = useFeedback();
  return (
    <button type="button" role="switch" aria-checked={soundOn} className="dd-switch" onClick={() => setSoundOn(!soundOn)}>
      <span className="dd-switch-text">
        <span>أصوات التنبيهات</span>
        <small>{soundOn ? "مفعّلة" : "مكتومة"}</small>
      </span>
      <span className="sw" aria-hidden="true"><span className="knob" /></span>
    </button>
  );
}

export function UserMenu({ user, customer, onLogout }: { user: UserSummary; customer: boolean; onLogout: () => void }) {
  return (
    <Dropdown className="user-dd" onOpen={() => window.dispatchEvent(new Event(NAV_CLOSE))} label={<><AvatarOf user={user} /><span className="name">{user.displayName}</span></>}>
      <div className="dd-head">
        <strong>{user.displayName}</strong>
        <span>{user.roles.map(r => roleAr[r] ?? r).join("، ")}</span>
      </div>
      <DdLink to="/profile">ملفي الشخصي</DdLink>
      <DdLink to="/account">حسابي وأمانه</DdLink>
      {customer && <DdLink to="/addresses">عناويني</DdLink>}
      <DdLink to="/support">الدعم والمساعدة</DdLink>
      <div className="dd-sep" />
      <SoundSwitch />
      <div className="dd-sep" />
      <button type="button" className="dd-item dd-logout" onClick={onLogout}>تسجيل الخروج</button>
    </Dropdown>
  );
}

export function StaffMenu({ children }: { children: ReactNode }) {
  const { pathname } = useLocation();
  return <Dropdown className="staff-dd" active={pathname.startsWith("/admin")} label="الإدارة">{children}</Dropdown>;
}

export { Link };
