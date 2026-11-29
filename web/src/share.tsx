import { useState } from "react";
import { BrandedQr } from "./brandedQr";
import { useFeedback } from "./feedback";

/** رابط الملف العام للمدرس (بلا أي معرّفات تتبّع). */
export const teacherUrl = (id: string, origin = window.location.origin) => `${origin}/teachers/${id}`;

export function shareText(name: string) { return `${name} — مدرس على نبراس`; }

export const shareLinks = (url: string, text: string) => ({
  whatsapp: `https://wa.me/?text=${encodeURIComponent(`${text}\n${url}`)}`,
  telegram: `https://t.me/share/url?url=${encodeURIComponent(url)}&text=${encodeURIComponent(text)}`,
  x: `https://twitter.com/intent/tweet?url=${encodeURIComponent(url)}&text=${encodeURIComponent(text)}`
});

async function copy(text: string): Promise<boolean> {
  try { await navigator.clipboard.writeText(text); return true; } catch { /* ننتقل للاحتياط */ }
  try {
    const ta = document.createElement("textarea");
    ta.value = text; ta.setAttribute("readonly", ""); ta.style.position = "fixed"; ta.style.opacity = "0";
    document.body.appendChild(ta); ta.select();
    const ok = document.execCommand("copy"); ta.remove(); return ok;
  } catch { return false; }
}

const Svg = ({ d }: { d: string }) => <svg viewBox="0 0 24 24" aria-hidden="true" fill="currentColor"><path d={d} /></svg>;
const ICON = {
  share: "M18 16.1c-.8 0-1.5.3-2 .8l-7.1-4.2c.1-.2.1-.5.1-.7s0-.5-.1-.7L16 7.2c.5.5 1.2.8 2 .8 1.7 0 3-1.3 3-3s-1.3-3-3-3-3 1.3-3 3c0 .2 0 .5.1.7L8 9.8C7.5 9.3 6.8 9 6 9c-1.7 0-3 1.3-3 3s1.3 3 3 3c.8 0 1.5-.3 2-.8l7.1 4.2c-.1.2-.1.4-.1.6 0 1.6 1.3 2.9 2.9 2.9s2.9-1.3 2.9-2.9-1.2-2.9-2.8-2.9Z",
  copy: "M16 1H4C2.9 1 2 1.9 2 3v14h2V3h12V1Zm3 4H8C6.9 5 6 5.9 6 7v14c0 1.1.9 2 2 2h11c1.1 0 2-.9 2-2V7c0-1.1-.9-2-2-2Zm0 16H8V7h11v14Z",
  whatsapp: "M12 2a10 10 0 0 0-8.6 15.1L2 22l5-1.3A10 10 0 1 0 12 2Zm5.8 14.2c-.2.7-1.4 1.3-1.9 1.3-.5.1-1.1.1-1.8-.1-.4-.1-.9-.3-1.6-.6-2.8-1.2-4.6-4-4.7-4.2-.1-.2-1.1-1.5-1.1-2.8s.7-2 .9-2.3c.2-.3.5-.3.7-.3h.5c.2 0 .4 0 .6.5l.8 2c.1.1.1.3 0 .5l-.3.4-.4.5c-.1.1-.3.3-.1.6.2.3.7 1.2 1.5 1.9 1 .9 1.9 1.2 2.2 1.3.3.1.4.1.6-.1l.8-1c.2-.3.4-.2.6-.1l1.9.9c.3.1.5.2.5.3.1.1.1.7-.1 1.3Z",
  telegram: "M21.9 4.3 18.6 19.7c-.2 1.1-.9 1.4-1.8.9l-5-3.7-2.4 2.3c-.3.3-.5.5-1 .5l.4-5.1 9.3-8.4c.4-.4-.1-.6-.6-.2L6.1 13.2 1.2 11.7c-1.1-.3-1.1-1.1.2-1.6L20.5 2.7c.9-.3 1.7.2 1.4 1.6Z",
  x: "M17.8 3h3.1l-6.8 7.7L22 21h-6.2l-4.9-6.4L5.3 21H2.2l7.3-8.3L2 3h6.4l4.4 5.8L17.8 3Zm-1.1 16.2h1.7L7.4 4.7H5.6l11.1 14.5Z",
  qr: "M3 3h8v8H3V3Zm2 2v4h4V5H5Zm8-2h8v8h-8V3Zm2 2v4h4V5h-4ZM3 13h8v8H3v-8Zm2 2v4h4v-4H5Zm8-2h3v3h-3v-3Zm5 0h3v3h-3v-3Zm-5 5h3v3h-3v-3Zm5 0h3v3h-3v-3Z"
};

/** مشاركة ملف المدرس: أيقونات واضحة، مشاركة الجهاز إن وُجدت، حقل رابط بزر نسخ، وباركود بهوية نبراس عند الطلب. */
export function ShareProfile({ teacherId, name }: { teacherId: string; name: string }) {
  const fb = useFeedback();
  const [qr, setQr] = useState(false);
  const [copied, setCopied] = useState(false);
  const url = teacherUrl(teacherId);
  const text = shareText(name);
  const links = shareLinks(url, text);
  const canNative = typeof navigator !== "undefined" && typeof navigator.share === "function";

  async function native() {
    try { await navigator.share({ title: text, text, url }); }
    catch (e) { if ((e as { name?: string })?.name !== "AbortError") fb.error("تعذّرت المشاركة، انسخ الرابط بدلًا من ذلك."); }
  }
  async function doCopy() {
    if (await copy(url)) { fb.success("تم نسخ الرابط."); setCopied(true); setTimeout(() => setCopied(false), 2000); }
    else fb.error("تعذّر النسخ، انسخ الرابط يدويًا.");
  }

  return (
    <section className="share-wrap" aria-label="مشاركة الملف">
      <div className="share-head">
        <h3>شارك هذا الملف</h3>
        <div className="share-icons">
          {canNative && <button type="button" className="share-ic main" onClick={native}><Svg d={ICON.share} />مشاركة</button>}
          <a className="share-ic wa" href={links.whatsapp} target="_blank" rel="noopener noreferrer"><Svg d={ICON.whatsapp} />واتساب</a>
          <a className="share-ic tg" href={links.telegram} target="_blank" rel="noopener noreferrer"><Svg d={ICON.telegram} />تيليجرام</a>
          <a className="share-ic" href={links.x} target="_blank" rel="noopener noreferrer"><Svg d={ICON.x} />X</a>
          <button type="button" className={qr ? "share-ic on" : "share-ic"} aria-expanded={qr} onClick={() => setQr(v => !v)}><Svg d={ICON.qr} />{qr ? "إخفاء الباركود" : "باركود QR"}</button>
        </div>
      </div>
      <div className="share-copy">
        <input readOnly value={url} aria-label="رابط الملف" onFocus={e => e.currentTarget.select()} dir="ltr" />
        <button type="button" onClick={doCopy}><Svg d={ICON.copy} />{copied ? "تم النسخ" : "نسخ الرابط"}</button>
      </div>
      {qr && <div className="share-qr"><BrandedQr value={url} label={`باركود رابط ملف ${name}`} fileName={`nibras-${teacherId}`} /></div>}
    </section>
  );
}
