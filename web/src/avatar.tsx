import { useEffect, useState, useSyncExternalStore } from "react";
import { fetchBlob } from "./api";
import { useAuth } from "./auth";

/** مخزن صغير لصورة المستخدم الحالي: يُحمَّل مرة واحدة ويُشارَك بين الترويسة وصفحة الملف الشخصي. */
interface Snap { url: string | null; owner: string | null }
let snap: Snap = { url: null, owner: null };
const listeners = new Set<() => void>();
const emit = (next: Snap) => {
  if (snap.url && snap.url !== next.url) URL.revokeObjectURL(snap.url);
  snap = next; listeners.forEach(l => l());
};
const subscribe = (l: () => void) => { listeners.add(l); return () => { listeners.delete(l); }; };
const getSnap = () => snap;

export function clearMyAvatar() { if (snap.url || snap.owner) emit({ url: null, owner: null }); }
export function setMyAvatar(userId: string, blob: Blob | null) {
  emit({ url: blob ? URL.createObjectURL(blob) : null, owner: userId });
}
export async function loadMyAvatar(userId: string) {
  if (snap.owner === userId && snap.url) return;
  try { setMyAvatar(userId, await fetchBlob("/me/avatar")); } catch { emit({ url: null, owner: userId }); }
}

/** يحمّل صورة المستخدم الحالي عند الدخول إن كانت له صورة، ويمسحها عند الخروج. */
export function useMyAvatarLoader() {
  const { user } = useAuth();
  const id = user?.id, has = user?.hasAvatar;
  useEffect(() => {
    if (!id) { clearMyAvatar(); return; }
    if (has) void loadMyAvatar(id);
  }, [id, has]);
}

interface AvatarProps { name: string; src?: string | null; className?: string }

/** صورة دائرية مع بديل: الحرف الأول من الاسم إن لم توجد صورة أو فشل تحميلها. */
export function Avatar({ name, src, className = "" }: AvatarProps) {
  const [failed, setFailed] = useState(false);
  useEffect(() => { setFailed(false); }, [src]);
  const initial = name.trim().charAt(0);
  return (
    <span className={`avatar ${className}`.trim()} aria-hidden="true">
      {src && !failed ? <img src={src} alt="" onError={() => setFailed(true)} /> : initial}
    </span>
  );
}

/** صورة المستخدم الحالي (من المخزن). */
export function MyAvatar({ className = "" }: { className?: string }) {
  const { user } = useAuth();
  return <AvatarOf user={user} className={className} />;
}

/** صورة مستخدم معيّن من المخزن دون الحاجة إلى AuthProvider (يستعملها الشريط العلوي). */
export function AvatarOf({ user, className = "" }: { user: { id: string; displayName: string } | null; className?: string }) {
  const s = useSyncExternalStore(subscribe, getSnap);
  return <Avatar name={user?.displayName ?? ""} src={user && s.owner === user.id ? s.url : null} className={className} />;
}

/** صورة مدرس منشور (عامة). تُطلب فقط إن كان له صورة (hasAvatar) لتفادي طلبات 404. */
export function TeacherAvatar({ id, name, has, className = "" }: { id: string; name: string; has?: boolean; className?: string }) {
  return <Avatar name={name} src={has ? `/api/v1/teachers/${id}/avatar` : null} className={className} />;
}
